package main

import (
	"context"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"os"
	"os/signal"
	"strings"
	"syscall"
	"time"

	"notification-service/internal/config"
	"notification-service/internal/notification"

	"github.com/segmentio/kafka-go"
)

const (
	httpIdleTimeout     = 60 * time.Second
	shutdownTimeout     = 5 * time.Second
	consumerStopTimeout = 5 * time.Second
)

func main() {
	if len(os.Args) == 2 && os.Args[1] == "healthcheck" {
		if err := runHealthcheck(); err != nil {
			slog.Error("notification healthcheck failed", "error", err)
			os.Exit(1)
		}
		return
	}

	if err := run(); err != nil {
		slog.Error("notification service stopped with an error", "error", err)
		os.Exit(1)
	}
}

func runHealthcheck() error {
	url := strings.TrimSpace(os.Getenv("HEALTHCHECK_URL"))
	if url == "" {
		url = "http://127.0.0.1:8080/health"
	}

	ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
	defer cancel()
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return fmt.Errorf("create healthcheck request: %w", err)
	}
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		return fmt.Errorf("call health endpoint: %w", err)
	}
	defer response.Body.Close()
	_, _ = io.Copy(io.Discard, response.Body)
	if response.StatusCode != http.StatusOK {
		return fmt.Errorf("health endpoint returned %s", response.Status)
	}
	return nil
}

func run() error {
	cfg, err := config.LoadFromEnv()
	if err != nil {
		return err
	}

	logger := slog.New(slog.NewJSONHandler(os.Stdout, nil))
	slog.SetDefault(logger)

	reader := newKafkaReader(cfg)
	hub := notification.NewHub(0, notification.WithLogger(logger))
	consumer := notification.NewConsumer(reader, hub, logger)
	server := newHTTPServer(cfg, hub)

	signalContext, stopSignals := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stopSignals()
	ctx, cancel := context.WithCancel(signalContext)

	consumerDone := make(chan error, 1)
	go func() {
		consumerDone <- consumer.Run(ctx)
	}()

	serverDone := make(chan error, 1)
	go func() {
		serverDone <- server.ListenAndServe()
	}()

	var runErr error
	consumerFinished := false
	select {
	case <-ctx.Done():
	case err := <-serverDone:
		if err != nil && !errors.Is(err, http.ErrServerClosed) {
			runErr = fmt.Errorf("serve HTTP: %w", err)
		}
	case err := <-consumerDone:
		consumerFinished = true
		if err != nil {
			runErr = fmt.Errorf("run Kafka consumer: %w", err)
		} else if ctx.Err() == nil {
			runErr = errors.New("Kafka consumer stopped unexpectedly")
		}
	}

	cancel()
	hub.Close()

	shutdownContext, shutdownCancel := context.WithTimeout(context.Background(), shutdownTimeout)
	if err := server.Shutdown(shutdownContext); err != nil {
		runErr = errors.Join(runErr, fmt.Errorf("shut down HTTP server: %w", err))
	}
	shutdownCancel()

	if err := reader.Close(); err != nil {
		runErr = errors.Join(runErr, fmt.Errorf("close Kafka reader: %w", err))
	}

	if !consumerFinished {
		timer := time.NewTimer(consumerStopTimeout)
		select {
		case err := <-consumerDone:
			if err != nil {
				runErr = errors.Join(runErr, fmt.Errorf("stop Kafka consumer: %w", err))
			}
		case <-timer.C:
			runErr = errors.Join(runErr, errors.New("Kafka consumer did not stop before timeout"))
		}
		timer.Stop()
	}

	return runErr
}

func newKafkaReader(cfg config.Config) *kafka.Reader {
	return kafka.NewReader(kafka.ReaderConfig{
		Brokers:     cfg.KafkaBrokers,
		Topic:       cfg.KafkaTopic,
		GroupID:     cfg.KafkaGroupID,
		StartOffset: kafkaStartOffset(cfg.KafkaStartOffset),
		MinBytes:    1e3,
		MaxBytes:    10e6,
	})
}

func kafkaStartOffset(value string) int64 {
	if value == "latest" {
		return kafka.LastOffset
	}
	return kafka.FirstOffset
}

func newHTTPServer(cfg config.Config, hub *notification.Hub) *http.Server {
	return &http.Server{
		Addr:              cfg.HTTPAddr,
		Handler:           notification.NewHTTPHandler(hub),
		ReadHeaderTimeout: 5 * time.Second,
		IdleTimeout:       httpIdleTimeout,
	}
}
