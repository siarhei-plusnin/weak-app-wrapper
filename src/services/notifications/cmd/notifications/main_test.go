package main

import (
	"net/http"
	"net/http/httptest"
	"testing"
	"time"

	"notification-service/internal/config"
	"notification-service/internal/notification"

	"github.com/segmentio/kafka-go"
)

func TestKafkaStartOffset(t *testing.T) {
	tests := []struct {
		value string
		want  int64
	}{
		{value: "earliest", want: kafka.FirstOffset},
		{value: "latest", want: kafka.LastOffset},
		{value: "", want: kafka.FirstOffset},
	}

	for _, test := range tests {
		if got := kafkaStartOffset(test.value); got != test.want {
			t.Errorf("kafkaStartOffset(%q) = %d, want %d", test.value, got, test.want)
		}
	}
}

func TestNewHTTPServerUsesSafeTimeouts(t *testing.T) {
	hub := notification.NewHub(4)
	defer hub.Close()

	server := newHTTPServer(config.Config{HTTPAddr: ":8080"}, hub)
	if server.ReadHeaderTimeout != 5*time.Second {
		t.Errorf("ReadHeaderTimeout = %s, want 5s", server.ReadHeaderTimeout)
	}
	if server.IdleTimeout != httpIdleTimeout {
		t.Errorf("IdleTimeout = %s, want %s", server.IdleTimeout, httpIdleTimeout)
	}
	if server.WriteTimeout != 0 {
		t.Errorf("WriteTimeout = %s, want 0 for WebSocket writes", server.WriteTimeout)
	}
}

func TestRunHealthcheck(t *testing.T) {
	tests := []struct {
		name       string
		statusCode int
		wantErr    bool
	}{
		{name: "ready", statusCode: http.StatusOK},
		{name: "unavailable", statusCode: http.StatusServiceUnavailable, wantErr: true},
	}

	for _, test := range tests {
		t.Run(test.name, func(t *testing.T) {
			server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
				w.WriteHeader(test.statusCode)
			}))
			defer server.Close()
			t.Setenv("HEALTHCHECK_URL", server.URL)

			err := runHealthcheck()
			if (err != nil) != test.wantErr {
				t.Fatalf("runHealthcheck() error = %v, wantErr %v", err, test.wantErr)
			}
		})
	}
}

func TestRunRejectsInvalidConfiguration(t *testing.T) {
	t.Setenv("KAFKA_BOOTSTRAP_SERVERS", "kafka-a:9092,,kafka-b:9092")
	if err := run(); err == nil {
		t.Fatal("run() error = nil, want configuration error")
	}
}
