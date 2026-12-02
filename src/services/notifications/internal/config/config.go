package config

import (
	"fmt"
	"os"
	"strings"
)

const (
	defaultHTTPAddr              = ":8080"
	defaultKafkaBootstrapServers = "localhost:9092"
	defaultKafkaTopic            = "readings.processed"
	defaultKafkaGroupID          = "notification-service"
	defaultKafkaStartOffset      = "earliest"
)

type Config struct {
	HTTPAddr         string
	KafkaBrokers     []string
	KafkaTopic       string
	KafkaGroupID     string
	KafkaStartOffset string
}

func LoadFromEnv() (Config, error) {
	brokers, err := splitList("KAFKA_BOOTSTRAP_SERVERS", envOrDefault("KAFKA_BOOTSTRAP_SERVERS", defaultKafkaBootstrapServers))
	if err != nil {
		return Config{}, err
	}

	startOffset := strings.ToLower(envOrDefault("KAFKA_START_OFFSET", defaultKafkaStartOffset))
	if startOffset != "earliest" && startOffset != "latest" {
		return Config{}, fmt.Errorf("KAFKA_START_OFFSET must be either earliest or latest")
	}

	return Config{
		HTTPAddr:         envOrDefault("HTTP_ADDR", defaultHTTPAddr),
		KafkaBrokers:     brokers,
		KafkaTopic:       envOrDefault("KAFKA_TOPIC", defaultKafkaTopic),
		KafkaGroupID:     envOrDefault("KAFKA_GROUP_ID", defaultKafkaGroupID),
		KafkaStartOffset: startOffset,
	}, nil
}

func envOrDefault(name, defaultValue string) string {
	value := strings.TrimSpace(os.Getenv(name))
	if value == "" {
		return defaultValue
	}

	return value
}

func splitList(name, value string) ([]string, error) {
	parts := strings.Split(value, ",")
	items := make([]string, 0, len(parts))
	for _, part := range parts {
		item := strings.TrimSpace(part)
		if item == "" {
			return nil, fmt.Errorf("%s must be a comma-separated list without empty values", name)
		}

		items = append(items, item)
	}

	return items, nil
}
