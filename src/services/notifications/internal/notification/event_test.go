package notification

import (
	"encoding/json"
	"errors"
	"strings"
	"testing"
)

const schemaOneEvent = `{
	"schemaVersion": 1,
	"messageId": "event-1",
	"sourceMessageId": "poll-1",
	"readingId": "reading-1",
	"itemIndex": 0,
	"source": "weakapp",
	"type": "air_quality",
	"name": "Living room",
	"locationName": "Living room",
	"capturedAt": "2026-11-23T10:00:00Z",
	"receivedAt": "2026-11-23T10:00:01Z",
	"processedAt": "2026-11-23T10:00:02Z",
	"payload": {"co2": 420},
	"rawRecord": {"private": "must not be forwarded"}
}`

const minimalSchemaOneEvent = `{
	"schemaVersion": 1,
	"readingId": "reading-1",
	"source": "weakapp",
	"type": "air_quality",
	"name": "Living room",
	"capturedAt": "2026-11-23T10:00:00Z",
	"payload": {"co2": 420}
}`

func TestDecodeEventSchemaOne(t *testing.T) {
	event, err := DecodeEvent([]byte(schemaOneEvent))
	if err != nil {
		t.Fatalf("DecodeEvent() error = %v", err)
	}
	if event.SchemaVersion != 1 {
		t.Errorf("SchemaVersion = %d, want 1", event.SchemaVersion)
	}
	if event.ReadingID != "reading-1" {
		t.Errorf("ReadingID = %q, want reading-1", event.ReadingID)
	}
	if event.LocationName == nil || *event.LocationName != "Living room" {
		t.Errorf("LocationName = %v, want Living room", event.LocationName)
	}
	if got, want := string(event.Payload), `{"co2": 420}`; got != want {
		t.Errorf("Payload = %q, want %q", got, want)
	}

	clientEvent, err := json.Marshal(event)
	if err != nil {
		t.Fatalf("json.Marshal() error = %v", err)
	}
	for _, field := range []string{"rawRecord", "messageId", "sourceMessageId", "itemIndex", "receivedAt"} {
		if strings.Contains(string(clientEvent), field) {
			t.Fatalf("client event leaked unused field %q: %s", field, clientEvent)
		}
	}
}

func TestDecodeEventAllowsOptionalFields(t *testing.T) {
	event, err := DecodeEvent([]byte(minimalSchemaOneEvent))
	if err != nil {
		t.Fatalf("DecodeEvent() error = %v", err)
	}
	if event.LocationName != nil {
		t.Errorf("LocationName = %v, want nil", event.LocationName)
	}
	if event.ProcessedAt != nil {
		t.Errorf("ProcessedAt = %v, want nil", event.ProcessedAt)
	}
}

func TestDecodeEventForwardsDifferentLocationName(t *testing.T) {
	data := strings.Replace(schemaOneEvent, `"locationName": "Living room"`, `"locationName": "Kitchen"`, 1)
	event, err := DecodeEvent([]byte(data))
	if err != nil {
		t.Fatalf("DecodeEvent() error = %v", err)
	}
	if event.LocationName == nil || *event.LocationName != "Kitchen" {
		t.Errorf("LocationName = %v, want Kitchen", event.LocationName)
	}
}

func TestDecodeEventSchemaZeroAsInvalidation(t *testing.T) {
	event, err := DecodeEvent([]byte(`{
		"schemaVersion": 0,
		"messageId": "legacy-event",
		"readingId": "legacy-reading",
		"payload": {"old": true},
		"rawRecord": {"must": "not be forwarded"}
	}`))
	if err != nil {
		t.Fatalf("DecodeEvent() error = %v", err)
	}

	clientEvent, err := json.Marshal(event)
	if err != nil {
		t.Fatalf("json.Marshal() error = %v", err)
	}
	if got, want := string(clientEvent), `{"schemaVersion":0}`; got != want {
		t.Fatalf("legacy invalidation = %s, want %s", got, want)
	}
}

func TestDecodeEventRejectsInvalidEvents(t *testing.T) {
	tests := []struct {
		name string
		json string
	}{
		{
			name: "malformed json",
			json: `{"schemaVersion":`,
		},
		{
			name: "missing version",
			json: `{"readingId":"reading-1"}`,
		},
		{
			name: "null version",
			json: `{"schemaVersion":null}`,
		},
		{
			name: "fractional version",
			json: `{"schemaVersion":1.5}`,
		},
		{
			name: "string version",
			json: `{"schemaVersion":"1"}`,
		},
		{
			name: "boolean version",
			json: `{"schemaVersion":true}`,
		},
		{
			name: "missing reading id",
			json: strings.Replace(schemaOneEvent, `"readingId": "reading-1"`, `"readingId": ""`, 1),
		},
		{
			name: "missing source",
			json: strings.Replace(schemaOneEvent, `"source": "weakapp"`, `"source": ""`, 1),
		},
		{
			name: "missing type",
			json: strings.Replace(schemaOneEvent, `"type": "air_quality"`, `"type": ""`, 1),
		},
		{
			name: "missing name",
			json: strings.Replace(schemaOneEvent, `"name": "Living room"`, `"name": ""`, 1),
		},
		{
			name: "missing capturedAt",
			json: strings.Replace(schemaOneEvent, `"capturedAt": "2026-11-23T10:00:00Z"`, `"capturedAt": null`, 1),
		},
		{
			name: "missing payload",
			json: strings.Replace(schemaOneEvent, `"payload": {"co2": 420},`, ``, 1),
		},
		{
			name: "null payload",
			json: strings.Replace(schemaOneEvent, `"payload": {"co2": 420}`, `"payload": null`, 1),
		},
		{
			name: "array payload",
			json: strings.Replace(schemaOneEvent, `"payload": {"co2": 420}`, `"payload": []`, 1),
		},
	}

	for _, test := range tests {
		t.Run(test.name, func(t *testing.T) {
			if _, err := DecodeEvent([]byte(test.json)); err == nil {
				t.Fatal("DecodeEvent() error = nil, want a validation error")
			}
		})
	}
}

func TestDecodeEventRejectsUnknownSchemaVersion(t *testing.T) {
	_, err := DecodeEvent([]byte(`{"schemaVersion":2}`))
	if !errors.Is(err, ErrUnsupportedSchemaVersion) {
		t.Fatalf("DecodeEvent() error = %v, want ErrUnsupportedSchemaVersion", err)
	}
}
