package notification

import (
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync"
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

func TestHealthEndpoint(t *testing.T) {
	hub := NewHub(4)
	defer hub.Close()

	server := httptest.NewServer(NewHTTPHandler(hub))
	defer server.Close()

	response, err := http.Get(server.URL + "/health")
	if err != nil {
		t.Fatalf("GET /health error = %v", err)
	}
	defer response.Body.Close()

	body, err := io.ReadAll(response.Body)
	if err != nil {
		t.Fatalf("read health response: %v", err)
	}
	if response.StatusCode != http.StatusOK {
		t.Fatalf("health status = %d, want %d", response.StatusCode, http.StatusOK)
	}
	if got, want := strings.TrimSpace(string(body)), `{"status":"ok"}`; got != want {
		t.Errorf("health body = %q, want %q", got, want)
	}
}

func TestHubBroadcastAndReconnect(t *testing.T) {
	hub := NewHub(4)
	server := httptest.NewServer(NewHTTPHandler(hub))
	t.Cleanup(func() {
		hub.Close()
		server.Close()
	})

	first := dialWebSocket(t, server.URL)
	waitForClientCount(t, hub, 1)

	firstEvent := []byte(`{"schemaVersion":1,"readingId":"reading-1"}`)
	if got := hub.Broadcast(firstEvent); got != 1 {
		t.Fatalf("Broadcast() delivered to %d clients, want 1", got)
	}
	assertWebSocketMessage(t, first, string(firstEvent))
	_ = first.Close()
	waitForClientCount(t, hub, 0)

	reconnected := dialWebSocket(t, server.URL)
	defer reconnected.Close()
	waitForClientCount(t, hub, 1)

	secondEvent := []byte(`{"schemaVersion":1,"readingId":"reading-2"}`)
	if got := hub.Broadcast(secondEvent); got != 1 {
		t.Fatalf("Broadcast() after reconnect delivered to %d clients, want 1", got)
	}
	assertWebSocketMessage(t, reconnected, string(secondEvent))
}

func TestHubRejectsConnectionsAtClientLimit(t *testing.T) {
	hub := NewHub(4, WithMaxClients(1))
	server := httptest.NewServer(NewHTTPHandler(hub))
	t.Cleanup(func() {
		hub.Close()
		server.Close()
	})

	first := dialWebSocket(t, server.URL)
	defer first.Close()
	waitForClientCount(t, hub, 1)

	url := "ws" + strings.TrimPrefix(server.URL, "http") + "/ws"
	second, response, err := websocket.DefaultDialer.Dial(url, nil)
	if err == nil {
		second.Close()
		t.Fatal("second WebSocket dial succeeded despite client limit")
	}
	if response == nil {
		t.Fatalf("second WebSocket dial error = %v, want HTTP response", err)
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusServiceUnavailable {
		t.Errorf("second WebSocket status = %d, want %d", response.StatusCode, http.StatusServiceUnavailable)
	}
}

func TestHubRejectsCrossOriginUpgrade(t *testing.T) {
	hub := NewHub(4)
	server := httptest.NewServer(NewHTTPHandler(hub))
	t.Cleanup(func() {
		hub.Close()
		server.Close()
	})

	url := "ws" + strings.TrimPrefix(server.URL, "http") + "/ws"
	headers := http.Header{"Origin": []string{"https://evil.example"}}
	conn, response, err := websocket.DefaultDialer.Dial(url, headers)
	if err == nil {
		conn.Close()
		t.Fatal("cross-origin WebSocket dial succeeded")
	}
	if response == nil {
		t.Fatalf("cross-origin WebSocket dial error = %v, want HTTP response", err)
	}
	defer response.Body.Close()
	if response.StatusCode != http.StatusForbidden {
		t.Errorf("cross-origin WebSocket status = %d, want %d", response.StatusCode, http.StatusForbidden)
	}
}

func TestHubEvictsSlowClient(t *testing.T) {
	hub := NewHub(1, WithLogger(slog.New(slog.NewTextHandler(io.Discard, nil))))
	defer hub.Close()
	client := &client{hub: hub, send: make(chan []byte, 1)}
	if err := hub.register(client); err != nil {
		t.Fatalf("register client: %v", err)
	}

	if got := hub.Broadcast([]byte("first")); got != 1 {
		t.Fatalf("first Broadcast() delivered to %d clients, want 1", got)
	}
	if got := hub.Broadcast([]byte("second")); got != 0 {
		t.Fatalf("second Broadcast() delivered to %d clients, want 0", got)
	}
	if got := hub.ClientCount(); got != 0 {
		t.Errorf("client count after eviction = %d, want 0", got)
	}
	if message, ok := <-client.send; !ok || string(message) != "first" {
		t.Errorf("queued message = %q, open = %v; want first and open", message, ok)
	}
	if _, ok := <-client.send; ok {
		t.Fatal("evicted client send channel remains open")
	}
}

func TestHubConcurrentBroadcastAndClose(t *testing.T) {
	hub := NewHub(8, WithLogger(slog.New(slog.NewTextHandler(io.Discard, nil))))
	for range 16 {
		if err := hub.register(&client{hub: hub, send: make(chan []byte, 8)}); err != nil {
			t.Fatalf("register client: %v", err)
		}
	}

	var workers sync.WaitGroup
	for range 20 {
		workers.Add(1)
		go func() {
			defer workers.Done()
			hub.Broadcast([]byte(`{"schemaVersion":1}`))
		}()
	}
	for range 5 {
		workers.Add(1)
		go func() {
			defer workers.Done()
			hub.Close()
		}()
	}
	workers.Wait()

	if got := hub.ClientCount(); got != 0 {
		t.Errorf("client count after Close = %d, want 0", got)
	}
}

func dialWebSocket(t *testing.T, serverURL string) *websocket.Conn {
	t.Helper()

	url := "ws" + strings.TrimPrefix(serverURL, "http") + "/ws"
	conn, response, err := websocket.DefaultDialer.Dial(url, nil)
	if err != nil {
		if response != nil {
			response.Body.Close()
			t.Fatalf("websocket dial failed with HTTP status %d: %v", response.StatusCode, err)
		}
		t.Fatalf("websocket dial: %v", err)
	}
	return conn
}

func assertWebSocketMessage(t *testing.T, conn *websocket.Conn, want string) {
	t.Helper()
	assertWebSocketMessageWithin(t, conn, want, 2*time.Second)
}

func assertWebSocketMessageWithin(t *testing.T, conn *websocket.Conn, want string, timeout time.Duration) {
	t.Helper()

	if err := conn.SetReadDeadline(time.Now().Add(timeout)); err != nil {
		t.Fatalf("set websocket read deadline: %v", err)
	}
	messageType, message, err := conn.ReadMessage()
	if err != nil {
		t.Fatalf("read websocket message: %v", err)
	}
	if messageType != websocket.TextMessage {
		t.Errorf("websocket message type = %d, want %d", messageType, websocket.TextMessage)
	}
	if got := string(message); got != want {
		t.Errorf("websocket message = %q, want %q", got, want)
	}
}

func waitForClientCount(t *testing.T, hub *Hub, want int) {
	t.Helper()

	deadline := time.Now().Add(2 * time.Second)
	for time.Now().Before(deadline) {
		if hub.ClientCount() == want {
			return
		}
		time.Sleep(5 * time.Millisecond)
	}
	t.Fatalf("client count = %d, want %d", hub.ClientCount(), want)
}
