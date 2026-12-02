package notification

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"strings"
	"time"
)

var ErrUnsupportedSchemaVersion = errors.New("unsupported processed reading schema version")

type Event struct {
	SchemaVersion int             `json:"schemaVersion"`
	ReadingID     string          `json:"readingId,omitempty"`
	Source        string          `json:"source,omitempty"`
	Type          string          `json:"type,omitempty"`
	Name          string          `json:"name,omitempty"`
	LocationName  *string         `json:"locationName,omitempty"`
	CapturedAt    *time.Time      `json:"capturedAt,omitempty"`
	ProcessedAt   *time.Time      `json:"processedAt,omitempty"`
	Payload       json.RawMessage `json:"payload,omitempty"`
}

func DecodeEvent(data []byte) (Event, error) {
	var fields map[string]json.RawMessage
	if err := json.Unmarshal(data, &fields); err != nil {
		return Event{}, fmt.Errorf("decode processed reading event: %w", err)
	}
	if fields == nil {
		return Event{}, errors.New("processed reading event must be a JSON object")
	}

	versionJSON, ok := fields["schemaVersion"]
	if !ok {
		return Event{}, errors.New("processed reading event is missing schemaVersion")
	}
	if bytes.Equal(bytes.TrimSpace(versionJSON), []byte("null")) {
		return Event{}, errors.New("processed reading schemaVersion must be an integer")
	}

	var version int
	if err := json.Unmarshal(versionJSON, &version); err != nil {
		return Event{}, fmt.Errorf("processed reading schemaVersion must be an integer: %w", err)
	}

	if version == 0 {
		// Version 0 is an invalidation event. Clients refetch the current state
		// from GraphQL instead of receiving a legacy payload.
		return Event{SchemaVersion: 0}, nil
	}
	if version != 1 {
		return Event{}, fmt.Errorf("%w: %d", ErrUnsupportedSchemaVersion, version)
	}

	var event Event
	if err := json.Unmarshal(data, &event); err != nil {
		return Event{}, fmt.Errorf("decode processed reading event: %w", err)
	}
	event.SchemaVersion = 1

	if strings.TrimSpace(event.ReadingID) == "" ||
		strings.TrimSpace(event.Source) == "" ||
		strings.TrimSpace(event.Type) == "" ||
		strings.TrimSpace(event.Name) == "" {
		return Event{}, errors.New("schema-version-1 processed reading event has an empty required string")
	}
	if event.CapturedAt == nil || event.CapturedAt.IsZero() {
		return Event{}, errors.New("schema-version-1 processed reading event has an invalid capturedAt timestamp")
	}

	payload := bytes.TrimSpace(event.Payload)
	if len(payload) == 0 || payload[0] != '{' {
		return Event{}, errors.New("schema-version-1 payload must be a JSON object")
	}
	var payloadObject map[string]json.RawMessage
	if err := json.Unmarshal(payload, &payloadObject); err != nil || payloadObject == nil {
		return Event{}, errors.New("schema-version-1 payload must be a JSON object")
	}

	return event, nil
}
