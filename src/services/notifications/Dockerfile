FROM golang:1.26-alpine AS build
WORKDIR /src

COPY src/services/notifications/go.mod src/services/notifications/go.sum ./
RUN go mod download

COPY src/services/notifications/ ./
RUN CGO_ENABLED=0 GOOS=linux go build -o /app/notifications ./cmd/notifications

FROM scratch AS final
WORKDIR /app
EXPOSE 8080
COPY --from=build /app/notifications /notifications
USER 10001:10001
HEALTHCHECK --interval=10s --timeout=5s --start-period=15s --retries=3 CMD ["/notifications", "healthcheck"]
ENTRYPOINT ["/notifications"]
