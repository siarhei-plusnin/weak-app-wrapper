package notification

import (
	"errors"
	"log/slog"
	"net/http"
	"sync"
	"time"

	"github.com/gorilla/websocket"
)

const (
	defaultClientBuffer = 64
	defaultMaxClients   = 1024
	writeWait           = 10 * time.Second
	pongWait            = 60 * time.Second
	pingPeriod          = (pongWait * 9) / 10
	maxClientMessage    = 512
)

var (
	ErrHubClosed      = errors.New("WebSocket hub is closed")
	ErrTooManyClients = errors.New("WebSocket client limit reached")
	websocketUpgrader = websocket.Upgrader{
		HandshakeTimeout: 5 * time.Second,
		ReadBufferSize:   1024,
		WriteBufferSize:  1024,
	}
)

type Hub struct {
	mu         sync.Mutex
	clients    map[*client]struct{}
	bufferSize int
	maxClients int
	closed     bool
	logger     *slog.Logger
}

type client struct {
	hub  *Hub
	conn *websocket.Conn
	send chan []byte
}

type HubOption func(*Hub)

func WithMaxClients(maxClients int) HubOption {
	return func(hub *Hub) {
		if maxClients > 0 {
			hub.maxClients = maxClients
		}
	}
}

func WithLogger(logger *slog.Logger) HubOption {
	return func(hub *Hub) {
		if logger != nil {
			hub.logger = logger
		}
	}
}

func NewHub(clientBuffer int, options ...HubOption) *Hub {
	if clientBuffer < 1 {
		clientBuffer = defaultClientBuffer
	}

	hub := &Hub{
		clients:    make(map[*client]struct{}),
		bufferSize: clientBuffer,
		maxClients: defaultMaxClients,
		logger:     slog.Default(),
	}
	for _, option := range options {
		option(hub)
	}

	return hub
}

func (h *Hub) ServeWebSocket(w http.ResponseWriter, r *http.Request) {
	if err := h.checkAvailable(); err != nil {
		http.Error(w, err.Error(), http.StatusServiceUnavailable)
		return
	}

	conn, err := websocketUpgrader.Upgrade(w, r, nil)
	if err != nil {
		return
	}

	c := &client{
		hub:  h,
		conn: conn,
		send: make(chan []byte, h.bufferSize),
	}
	if err := h.register(c); err != nil {
		_ = conn.WriteControl(
			websocket.CloseMessage,
			websocket.FormatCloseMessage(websocket.CloseNormalClosure, err.Error()),
			time.Now().Add(writeWait),
		)
		_ = conn.Close()
		return
	}

	go c.writePump()
	c.readPump()
}

func (h *Hub) Broadcast(message []byte) int {
	if len(message) == 0 {
		return 0
	}

	payload := append([]byte(nil), message...)
	h.mu.Lock()
	if h.closed {
		h.mu.Unlock()
		return 0
	}

	delivered := 0
	var slowClients []*client
	for c := range h.clients {
		select {
		case c.send <- payload:
			delivered++
		default:
			delete(h.clients, c)
			close(c.send)
			slowClients = append(slowClients, c)
		}
	}
	h.mu.Unlock()

	if len(slowClients) > 0 {
		h.logger.Warn("evicting slow WebSocket clients", "count", len(slowClients))
	}
	for _, c := range slowClients {
		if c.conn != nil {
			_ = c.conn.Close()
		}
	}

	return delivered
}

func (h *Hub) ClientCount() int {
	h.mu.Lock()
	defer h.mu.Unlock()
	return len(h.clients)
}

func (h *Hub) Close() {
	h.mu.Lock()
	if h.closed {
		h.mu.Unlock()
		return
	}

	h.closed = true
	clients := make([]*client, 0, len(h.clients))
	for c := range h.clients {
		delete(h.clients, c)
		close(c.send)
		clients = append(clients, c)
	}
	h.mu.Unlock()

	for _, c := range clients {
		if c.conn != nil {
			_ = c.conn.Close()
		}
	}
}

func (h *Hub) checkAvailable() error {
	h.mu.Lock()
	defer h.mu.Unlock()

	if h.closed {
		return ErrHubClosed
	}
	if h.maxClients > 0 && len(h.clients) >= h.maxClients {
		return ErrTooManyClients
	}
	return nil
}

func (h *Hub) register(c *client) error {
	h.mu.Lock()
	defer h.mu.Unlock()

	if h.closed {
		return ErrHubClosed
	}
	if h.maxClients > 0 && len(h.clients) >= h.maxClients {
		return ErrTooManyClients
	}

	h.clients[c] = struct{}{}
	return nil
}

func (h *Hub) unregister(c *client) {
	h.mu.Lock()
	if _, exists := h.clients[c]; exists {
		delete(h.clients, c)
		close(c.send)
	}
	h.mu.Unlock()

	if c.conn != nil {
		_ = c.conn.Close()
	}
}

func (c *client) readPump() {
	defer c.hub.unregister(c)

	c.conn.SetReadLimit(maxClientMessage)
	if err := c.conn.SetReadDeadline(time.Now().Add(pongWait)); err != nil {
		return
	}
	c.conn.SetPongHandler(func(string) error {
		return c.conn.SetReadDeadline(time.Now().Add(pongWait))
	})

	for {
		if _, _, err := c.conn.ReadMessage(); err != nil {
			return
		}
		// Application messages from clients are ignored. This endpoint is
		// server-push only; the read loop exists for control frames and close.
	}
}

func (c *client) writePump() {
	ticker := time.NewTicker(pingPeriod)
	defer ticker.Stop()
	defer c.hub.unregister(c)

	for {
		select {
		case message, ok := <-c.send:
			if err := c.conn.SetWriteDeadline(time.Now().Add(writeWait)); err != nil {
				return
			}
			if !ok {
				_ = c.conn.WriteControl(
					websocket.CloseMessage,
					websocket.FormatCloseMessage(websocket.CloseNormalClosure, ""),
					time.Now().Add(writeWait),
				)
				return
			}
			if err := c.conn.WriteMessage(websocket.TextMessage, message); err != nil {
				return
			}
		case <-ticker.C:
			if err := c.conn.WriteControl(websocket.PingMessage, nil, time.Now().Add(writeWait)); err != nil {
				return
			}
		}
	}
}
