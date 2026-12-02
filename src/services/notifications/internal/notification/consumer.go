package notification

import (
	"context"
	"encoding/json"
	"errors"
	"log/slog"
	"time"

	"github.com/segmentio/kafka-go"
)

const (
	initialRetryDelay = 250 * time.Millisecond
	maxRetryDelay     = 5 * time.Second
)

var invalidationEvent = []byte(`{"schemaVersion":0}`)

type MessageReader interface {
	FetchMessage(context.Context) (kafka.Message, error)
	CommitMessages(context.Context, ...kafka.Message) error
}

type Consumer struct {
	reader MessageReader
	hub    *Hub
	logger *slog.Logger
}

func NewConsumer(reader MessageReader, hub *Hub, logger *slog.Logger) *Consumer {
	if logger == nil {
		logger = slog.Default()
	}

	return &Consumer{
		reader: reader,
		hub:    hub,
		logger: logger,
	}
}

func (c *Consumer) Run(ctx context.Context) error {
	retryDelay := initialRetryDelay
	for {
		message, err := c.reader.FetchMessage(ctx)
		if err != nil {
			if ctx.Err() != nil {
				return nil
			}

			c.logger.Warn("failed to fetch processed reading from Kafka", "error", err)
			if !wait(ctx, retryDelay) {
				return nil
			}
			retryDelay = nextRetryDelay(retryDelay)
			continue
		}

		retryDelay = initialRetryDelay
		if err := c.processMessage(ctx, message); err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return err
		}
	}
}

func (c *Consumer) processMessage(ctx context.Context, message kafka.Message) error {
	event, err := DecodeEvent(message.Value)
	if err != nil {
		if errors.Is(err, ErrUnsupportedSchemaVersion) {
			c.logger.Warn(
				"unsupported processed reading schema; sending invalidation",
				"topic",
				message.Topic,
				"partition",
				message.Partition,
				"offset",
				message.Offset,
				"error",
				err,
			)
			c.hub.Broadcast(invalidationEvent)
			return c.commitMessage(ctx, message)
		}

		c.logger.Warn(
			"discarding invalid processed reading event",
			"topic",
			message.Topic,
			"partition",
			message.Partition,
			"offset",
			message.Offset,
			"error",
			err,
		)
		return c.commitMessage(ctx, message)
	}

	clientEvent, err := json.Marshal(event)
	if err != nil {
		c.logger.Warn(
			"discarding processed reading that could not be serialized",
			"topic",
			message.Topic,
			"partition",
			message.Partition,
			"offset",
			message.Offset,
			"error",
			err,
		)
		return c.commitMessage(ctx, message)
	}

	if delivered := c.hub.Broadcast(clientEvent); delivered == 0 {
		c.logger.Debug(
			"processed reading was not queued for any WebSocket client",
			"topic",
			message.Topic,
			"partition",
			message.Partition,
			"offset",
			message.Offset,
		)
	}
	return c.commitMessage(ctx, message)
}

func (c *Consumer) commitMessage(ctx context.Context, message kafka.Message) error {
	retryDelay := initialRetryDelay
	for {
		if err := c.reader.CommitMessages(ctx, message); err == nil {
			return nil
		} else if ctx.Err() != nil {
			return ctx.Err()
		} else {
			c.logger.Warn(
				"failed to commit processed reading offset; retrying",
				"topic",
				message.Topic,
				"partition",
				message.Partition,
				"offset",
				message.Offset,
				"error",
				err,
			)
		}

		if !wait(ctx, retryDelay) {
			return ctx.Err()
		}
		retryDelay = nextRetryDelay(retryDelay)
	}
}

func wait(ctx context.Context, duration time.Duration) bool {
	timer := time.NewTimer(duration)
	defer timer.Stop()

	select {
	case <-ctx.Done():
		return false
	case <-timer.C:
		return true
	}
}

func nextRetryDelay(current time.Duration) time.Duration {
	if current >= maxRetryDelay/2 {
		return maxRetryDelay
	}
	return current * 2
}
