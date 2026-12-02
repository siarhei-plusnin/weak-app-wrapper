package notification

import (
	"context"
	"errors"
	"io"
	"log/slog"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/segmentio/kafka-go"
)

const expectedSchemaOneEvent = `{"schemaVersion":1,"readingId":"reading-1","source":"weakapp","type":"air_quality","name":"Living room","locationName":"Living room","capturedAt":"2026-11-23T10:00:00Z","processedAt":"2026-11-23T10:00:02Z","payload":{"co2":420}}`

func TestConsumerBroadcastsEvents(t *testing.T) {
	hub := NewHub(4)
	server := httptest.NewServer(NewHTTPHandler(hub))
	t.Cleanup(func() {
		hub.Close()
		server.Close()
	})

	client := dialWebSocket(t, server.URL)
	defer client.Close()
	waitForClientCount(t, hub, 1)

	reader := newFakeReader(kafka.Message{
		Topic:     "readings.processed",
		Partition: 0,
		Offset:    1,
		Value:     []byte(schemaOneEvent),
	})
	consumer := NewConsumer(reader, hub, testLogger())

	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() {
		done <- consumer.Run(ctx)
	}()

	assertWebSocketMessage(t, client, expectedSchemaOneEvent)
	waitForCommitCount(t, reader, 1)

	cancel()
	waitForConsumerStop(t, done)
}

func TestConsumerBroadcastsInvalidationForUnsupportedSchema(t *testing.T) {
	hub := NewHub(4)
	server := httptest.NewServer(NewHTTPHandler(hub))
	t.Cleanup(func() {
		hub.Close()
		server.Close()
	})

	client := dialWebSocket(t, server.URL)
	defer client.Close()
	waitForClientCount(t, hub, 1)

	secondEvent := strings.ReplaceAll(schemaOneEvent, "reading-1", "reading-2")
	reader := newFakeReader(
		kafka.Message{Topic: "readings.processed", Partition: 0, Offset: 1, Value: []byte(`{"schemaVersion":99}`)},
		kafka.Message{Topic: "readings.processed", Partition: 0, Offset: 2, Value: []byte(secondEvent)},
	)
	consumer := NewConsumer(reader, hub, testLogger())

	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() {
		done <- consumer.Run(ctx)
	}()

	assertWebSocketMessage(t, client, `{"schemaVersion":0}`)
	assertWebSocketMessage(t, client, strings.ReplaceAll(expectedSchemaOneEvent, "reading-1", "reading-2"))
	waitForCommitCount(t, reader, 2)

	cancel()
	waitForConsumerStop(t, done)
}

func TestConsumerCommitsInvalidEvents(t *testing.T) {
	reader := newFakeReader(
		kafka.Message{Topic: "readings.processed", Offset: 1, Value: []byte(`not-json`)},
	)
	consumer := NewConsumer(reader, NewHub(1), testLogger())

	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() {
		done <- consumer.Run(ctx)
	}()

	waitForCommitCount(t, reader, 1)
	cancel()
	waitForConsumerStop(t, done)
}

func TestConsumerRetriesFailedCommit(t *testing.T) {
	reader := newFakeReader(kafka.Message{Topic: "readings.processed", Offset: 1, Value: []byte(schemaOneEvent)})
	reader.commitFailures = 2
	consumer := NewConsumer(reader, NewHub(1), testLogger())

	ctx, cancel := context.WithCancel(context.Background())
	done := make(chan error, 1)
	go func() {
		done <- consumer.Run(ctx)
	}()

	waitForCommitCount(t, reader, 1)
	if got := reader.commitCalls.Load(); got != 3 {
		t.Errorf("CommitMessages() called %d times, want 3", got)
	}
	cancel()
	waitForConsumerStop(t, done)
}

func testLogger() *slog.Logger {
	return slog.New(slog.NewTextHandler(io.Discard, nil))
}

type fakeReader struct {
	messages       chan kafka.Message
	committed      chan kafka.Message
	commitFailures int
	commitCalls    atomic.Int64
}

func newFakeReader(messages ...kafka.Message) *fakeReader {
	reader := &fakeReader{
		messages:  make(chan kafka.Message, len(messages)),
		committed: make(chan kafka.Message, len(messages)+10),
	}
	for _, message := range messages {
		reader.messages <- message
	}
	return reader
}

func (r *fakeReader) FetchMessage(ctx context.Context) (kafka.Message, error) {
	select {
	case <-ctx.Done():
		return kafka.Message{}, ctx.Err()
	case message := <-r.messages:
		return message, nil
	}
}

func (r *fakeReader) CommitMessages(ctx context.Context, messages ...kafka.Message) error {
	r.commitCalls.Add(1)

	fail := r.commitFailures > 0
	if fail {
		r.commitFailures--
	}
	if fail {
		return errors.New("commit unavailable")
	}

	for _, message := range messages {
		select {
		case <-ctx.Done():
			return ctx.Err()
		case r.committed <- message:
		}
	}
	return nil
}

func waitForConsumerStop(t *testing.T, done <-chan error) {
	t.Helper()
	select {
	case err := <-done:
		if err != nil {
			t.Fatalf("Consumer.Run() error = %v", err)
		}
	case <-time.After(2 * time.Second):
		t.Fatal("Consumer.Run() did not stop after cancellation")
	}
}

func waitForCommitCount(t *testing.T, reader *fakeReader, want int) {
	t.Helper()

	deadline := time.After(2 * time.Second)
	committed := 0
	for committed < want {
		select {
		case <-reader.committed:
			committed++
		case <-deadline:
			t.Fatalf("committed %d messages, want %d", committed, want)
		}
	}
}
