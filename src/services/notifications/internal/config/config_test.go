package config

import (
	"reflect"
	"testing"
)

func TestLoadFromEnvUsesDefaults(t *testing.T) {
	t.Setenv("HTTP_ADDR", "")
	t.Setenv("KAFKA_BOOTSTRAP_SERVERS", "")
	t.Setenv("KAFKA_TOPIC", "")
	t.Setenv("KAFKA_GROUP_ID", "")
	t.Setenv("KAFKA_START_OFFSET", "")

	got, err := LoadFromEnv()
	if err != nil {
		t.Fatalf("LoadFromEnv() error = %v", err)
	}

	want := Config{
		HTTPAddr:         ":8080",
		KafkaBrokers:     []string{"localhost:9092"},
		KafkaTopic:       "readings.processed",
		KafkaGroupID:     "notification-service",
		KafkaStartOffset: "earliest",
	}
	if !reflect.DeepEqual(got, want) {
		t.Errorf("LoadFromEnv() = %#v, want %#v", got, want)
	}
}

func TestLoadFromEnvParsesBrokerListAndStartOffset(t *testing.T) {
	t.Setenv("KAFKA_BOOTSTRAP_SERVERS", " kafka-a:9092, kafka-b:9092 ")
	t.Setenv("KAFKA_START_OFFSET", " LATEST ")

	got, err := LoadFromEnv()
	if err != nil {
		t.Fatalf("LoadFromEnv() error = %v", err)
	}
	if want := []string{"kafka-a:9092", "kafka-b:9092"}; !reflect.DeepEqual(got.KafkaBrokers, want) {
		t.Errorf("KafkaBrokers = %#v, want %#v", got.KafkaBrokers, want)
	}
	if got.KafkaStartOffset != "latest" {
		t.Errorf("KafkaStartOffset = %q, want latest", got.KafkaStartOffset)
	}
}

func TestLoadFromEnvRejectsInvalidValues(t *testing.T) {
	tests := []struct {
		name  string
		env   string
		value string
	}{
		{name: "empty broker", env: "KAFKA_BOOTSTRAP_SERVERS", value: "kafka-a:9092,,kafka-b:9092"},
		{name: "invalid start offset", env: "KAFKA_START_OFFSET", value: "middle"},
	}

	for _, test := range tests {
		t.Run(test.name, func(t *testing.T) {
			t.Setenv(test.env, test.value)
			if _, err := LoadFromEnv(); err == nil {
				t.Fatal("LoadFromEnv() error = nil, want a validation error")
			}
		})
	}
}
