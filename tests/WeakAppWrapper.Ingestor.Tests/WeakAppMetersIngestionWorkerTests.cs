using System.Collections;
using Confluent.Kafka;
using KafkaFlow;
using KafkaFlow.Producers;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WeakAppWrapper.Contracts.Messages;
using WeakAppWrapper.Ingestor;
using WeakAppWrapper.Ingestor.Application;
using WeakAppWrapper.Ingestor.Configuration;
using Xunit;

namespace WeakAppWrapper.Ingestor.Tests;

public sealed class WeakAppMetersIngestionWorkerTests
{
    [Fact]
    public async Task PublicationFailuresRetainTheSameEnvelopeAndDoNotFetchAnotherPoll()
    {
        int fetchCount = 0;
        var firstPublication = new TaskCompletionSource<DeliveryResult<byte[], byte[]>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var secondPublication = new TaskCompletionSource<DeliveryResult<byte[], byte[]>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var producer = new RecordingProducer(attempt =>
            attempt == 1 ? firstPublication.Task
            : attempt == 2 ? secondPublication.Task
            : Task.FromResult<DeliveryResult<byte[], byte[]>>(null!)
        );
        var client = new StubWeakAppMetersClient(_ =>
        {
            Interlocked.Increment(ref fetchCount);
            return Task.FromResult("[]");
        });
        WeakAppMetersIngestionWorker worker = CreateWorker(client, producer);
        using var stopping = new CancellationTokenSource();

        await worker.StartAsync(stopping.Token);
        try
        {
            await WaitUntilAsync(() => fetchCount == 1 && producer.AttemptCount == 1);
            await Task.Delay(50);
            Assert.Equal(1, fetchCount);

            firstPublication.SetException(new IOException("Kafka unavailable"));
            await WaitUntilAsync(() => producer.AttemptCount == 2);
            await Task.Delay(50);
            Assert.Equal(1, fetchCount);

            Assert.Equal(2, producer.Messages.Count);
            Assert.All(producer.Messages, message => Assert.Equal(producer.Messages[0].Message.MessageId, message.Key));
            Assert.Same(producer.Messages[0].Message, producer.Messages[1].Message);

            secondPublication.SetResult(null!);
            await WaitUntilAsync(() => producer.AttemptCount == 3);

            Assert.Equal(3, producer.Messages.Count);
            Assert.Equal(producer.Messages[0].Key, producer.Messages[1].Key);
            Assert.NotEqual(producer.Messages[0].Key, producer.Messages[2].Key);
            Assert.Equal(2, producer.Messages.Select(message => message.Message.FetchedAt).Distinct().Count());
        }
        finally
        {
            stopping.Cancel();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PublicationAttemptsAreBoundedAndTheWorkerPollsAgain()
    {
        int fetchCount = 0;
        var producer = new RecordingProducer(_ =>
            Task.FromException<DeliveryResult<byte[], byte[]>>(new IOException("Kafka unavailable"))
        );
        var client = new StubWeakAppMetersClient(_ =>
        {
            Interlocked.Increment(ref fetchCount);
            return Task.FromResult("[]");
        });
        WeakAppMetersIngestionWorker worker = CreateWorker(client, producer);
        using var stopping = new CancellationTokenSource();

        await worker.StartAsync(stopping.Token);
        try
        {
            await WaitUntilAsync(() => fetchCount == 2);

            Assert.True(producer.AttemptCount >= 5);
        }
        finally
        {
            stopping.Cancel();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task MalformedJsonIsNotPublishedAndTheWorkerPollsAgain()
    {
        int fetchCount = 0;
        var producer = new RecordingProducer();
        var client = new StubWeakAppMetersClient(_ =>
        {
            int attempt = Interlocked.Increment(ref fetchCount);
            return Task.FromResult(attempt == 1 ? "not-json" : "[]");
        });
        WeakAppMetersIngestionWorker worker = CreateWorker(client, producer);
        using var stopping = new CancellationTokenSource();

        await worker.StartAsync(stopping.Token);
        try
        {
            await WaitUntilAsync(() => fetchCount == 1);
            await Task.Delay(50);

            Assert.Equal(0, producer.AttemptCount);

            await WaitUntilAsync(() => producer.AttemptCount == 1);

            Assert.Single(producer.Messages);
        }
        finally
        {
            stopping.Cancel();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private static WeakAppMetersIngestionWorker CreateWorker(
        IWeakAppMetersClient client,
        RecordingProducer producer,
        KafkaConfiguration? kafka = null
    ) =>
        new(
            client,
            new StubProducerAccessor(producer),
            new TestOptionsMonitor<IngestorConfiguration>(
                TestConfiguration.CreateIngestor(
                    pollIntervalSeconds: 1,
                    publicationRetryDelayMilliseconds: 1,
                    publicationMaxDelayMilliseconds: 2
                )
            ),
            new TestOptionsMonitor<KafkaConfiguration>(kafka ?? TestConfiguration.CreateKafka()),
            NullLogger<WeakAppMetersIngestionWorker>.Instance
        );

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed record PublishedMessage(string Key, WeakAppMetersPolledMessage Message);

    private sealed class RecordingProducer(Func<int, Task<DeliveryResult<byte[], byte[]>>>? handler = null)
        : IMessageProducer
    {
        private int _attemptCount;

        public string ProducerName => WeakAppMetersIngestionWorker.KafkaProducerName;
        public int AttemptCount => Volatile.Read(ref _attemptCount);
        public List<PublishedMessage> Messages { get; } = [];

        public Task<DeliveryResult<byte[], byte[]>> ProduceAsync(
            string topic,
            object messageKey,
            object messageValue,
            IMessageHeaders headers = null!,
            int? partition = null
        )
        {
            int attempt = Interlocked.Increment(ref _attemptCount);
            lock (Messages)
            {
                Messages.Add(
                    new PublishedMessage(
                        Assert.IsType<string>(messageKey),
                        Assert.IsType<WeakAppMetersPolledMessage>(messageValue)
                    )
                );
            }

            return handler?.Invoke(attempt) ?? Task.FromResult<DeliveryResult<byte[], byte[]>>(null!);
        }

        public Task<DeliveryResult<byte[], byte[]>> ProduceAsync(
            object messageKey,
            object messageValue,
            IMessageHeaders headers = null!,
            int? partition = null
        ) => ProduceAsync("weakapp.meters.raw", messageKey, messageValue, headers, partition);

        public void Produce(
            string topic,
            object messageKey,
            object messageValue,
            IMessageHeaders headers = null!,
            Action<DeliveryReport<byte[], byte[]>> deliveryHandler = null!,
            int? partition = null
        ) => throw new NotSupportedException();

        public void Produce(
            object messageKey,
            object messageValue,
            IMessageHeaders headers = null!,
            Action<DeliveryReport<byte[], byte[]>> deliveryHandler = null!,
            int? partition = null
        ) => throw new NotSupportedException();

        public Task<IReadOnlyCollection<BatchProduceItem>> BatchProduceAsync(
            IReadOnlyCollection<BatchProduceItem> items,
            bool throwIfAnyProduceFail = true
        ) => throw new NotSupportedException();
    }

    private sealed class StubProducerAccessor(IMessageProducer producer) : IProducerAccessor
    {
        public IEnumerable<IMessageProducer> All => [producer];
        public IMessageProducer this[string name] => GetProducer(name);

        public IMessageProducer GetProducer(string name) =>
            name == producer.ProducerName ? producer : throw new KeyNotFoundException(name);

        public IMessageProducer GetProducer<TProducer>() => producer;
    }

    private sealed class StubWeakAppMetersClient(Func<CancellationToken, Task<string>> handler) : IWeakAppMetersClient
    {
        public Task<string> QueryMetersAsync(CancellationToken cancellationToken) => handler(cancellationToken);
    }

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
