//go:build integration

package notification

import (
	"context"
	"fmt"
	"log/slog"
	"net/http/httptest"
	"os"
	"strings"
	"testing"
	"time"

	"github.com/segmentio/kafka-go"
)

func TestKafkaToWebSocketIntegration(t *testing.T) {
	bootstrapServers := os.Getenv("KAFKA_BOOTSTRAP_SERVERS")
	if bootstrapServers == "" {
		bootstrapServers = "localhost:9092"
	}
	brokers := strings.Split(bootstrapServers, ",")
	suffix := fmt.Sprintf("%d", time.Now().UnixNano())
	sourceTopic := "notification.integration.source." + suffix
	groupID := "notification-integration-" + suffix

	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Minute)
	defer cancel()
	createKafkaTopics(t, ctx, brokers, sourceTopic)
	t.Cleanup(func() {
		deleteKafkaTopics(t, brokers, sourceTopic)
	})

	hub := NewHub(8)
	server := httptest.NewServer(NewHTTPHandler(hub))
	client := dialWebSocket(t, server.URL)
	t.Cleanup(func() {
		client.Close()
		hub.Close()
		server.Close()
	})
	waitForClientCount(t, hub, 1)

	reader := kafka.NewReader(kafka.ReaderConfig{
		Brokers:     brokers,
		Topic:       sourceTopic,
		GroupID:     groupID,
		StartOffset: kafka.FirstOffset,
		MinBytes:    1,
		MaxBytes:    10e6,
	})
	sourceWriter := &kafka.Writer{
		Addr:         kafka.TCP(brokers...),
		Topic:        sourceTopic,
		RequiredAcks: kafka.RequireAll,
		Balancer:     &kafka.Hash{},
	}
	t.Cleanup(func() {
		sourceWriter.Close()
		reader.Close()
	})

	consumer := NewConsumer(
		reader,
		hub,
		slog.New(slog.NewTextHandler(os.Stdout, &slog.HandlerOptions{Level: slog.LevelDebug})),
	)
	consumerDone := make(chan error, 1)
	go func() {
		consumerDone <- consumer.Run(ctx)
	}()

	writeKafkaMessage(t, ctx, sourceWriter, "reading-1", []byte(schemaOneEvent))
	assertWebSocketMessageWithin(t, client, expectedSchemaOneEvent, 20*time.Second)

	writeKafkaMessage(t, ctx, sourceWriter, "unsupported-1", []byte(`{"schemaVersion":99}`))
	assertWebSocketMessageWithin(t, client, `{"schemaVersion":0}`, 20*time.Second)

	secondEvent := strings.ReplaceAll(schemaOneEvent, "reading-1", "reading-2")
	writeKafkaMessage(t, ctx, sourceWriter, "reading-2", []byte(secondEvent))
	assertWebSocketMessageWithin(
		t,
		client,
		strings.ReplaceAll(expectedSchemaOneEvent, "reading-1", "reading-2"),
		20*time.Second,
	)

	cancel()
	waitForConsumerStop(t, consumerDone)
}

func writeKafkaMessage(t *testing.T, ctx context.Context, writer *kafka.Writer, key string, value []byte) {
	t.Helper()
	if err := writer.WriteMessages(ctx, kafka.Message{Key: []byte(key), Value: value}); err != nil {
		t.Fatalf("write Kafka message: %v", err)
	}
}

func createKafkaTopics(t *testing.T, ctx context.Context, brokers []string, topics ...string) {
	t.Helper()
	client := &kafka.Client{Addr: kafka.TCP(brokers[0]), Timeout: 10 * time.Second}
	configs := make([]kafka.TopicConfig, 0, len(topics))
	for _, topic := range topics {
		configs = append(configs, kafka.TopicConfig{
			Topic:             topic,
			NumPartitions:     1,
			ReplicationFactor: 1,
		})
	}
	var lastErr error
	for {
		response, err := client.CreateTopics(ctx, &kafka.CreateTopicsRequest{Addr: client.Addr, Topics: configs})
		if err == nil {
			lastErr = nil
			for topic, topicErr := range response.Errors {
				if topicErr != nil {
					lastErr = fmt.Errorf("create Kafka topic %s: %w", topic, topicErr)
				}
			}
			if lastErr == nil {
				return
			}
		} else {
			lastErr = err
		}

		select {
		case <-ctx.Done():
			t.Fatalf("create Kafka topics: %v", lastErr)
		case <-time.After(time.Second):
		}
	}
}

func deleteKafkaTopics(t *testing.T, brokers []string, topics ...string) {
	t.Helper()
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	client := &kafka.Client{Addr: kafka.TCP(brokers[0]), Timeout: 10 * time.Second}
	response, err := client.DeleteTopics(ctx, &kafka.DeleteTopicsRequest{Addr: client.Addr, Topics: topics})
	if err != nil {
		t.Logf("delete Kafka topics: %v", err)
		return
	}
	for topic, err := range response.Errors {
		if err != nil {
			t.Logf("delete Kafka topic %s: %v", topic, err)
		}
	}
}
