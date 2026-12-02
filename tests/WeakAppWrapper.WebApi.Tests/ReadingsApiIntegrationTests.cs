using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WeakAppWrapper.Persistence.Domain;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using Xunit;

namespace WeakAppWrapper.WebApi.Tests;

[Collection(PostgresApiTestGroup.Name)]
public sealed class ReadingsApiIntegrationTests(PostgresApiFixture fixture)
{
    [Fact]
    public async Task ReadingsEndpointFiltersSortsAndPaginatesWithTotalCount()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync(
            "/api/readings?page=1&pageSize=2&sortBy=name&sortDirection=asc"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement root = document.RootElement;

        Assert.Equal(7, root.GetProperty("totalCount").GetInt64());
        Assert.Equal(1, root.GetProperty("page").GetInt32());
        Assert.Equal(2, root.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, root.GetProperty("items").GetArrayLength());
        Assert.Equal("Garage", root.GetProperty("items")[0].GetProperty("name").GetString());
        Assert.Equal("Garage", root.GetProperty("items")[0].GetProperty("locationName").GetString());
        Assert.False(root.GetProperty("items")[0].TryGetProperty("rawRecord", out _));
    }

    [Fact]
    public async Task NumericRangeFilterRequiresAndUsesMetricKey()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync(
            "/api/readings?metricKey=co2&minValue=450&maxValue=550"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement items = document.RootElement.GetProperty("items");
        Assert.Single(items.EnumerateArray());
        Assert.Equal("Office", items[0].GetProperty("name").GetString());
        Assert.Equal(500, items[0].GetProperty("payload").GetProperty("co2").GetDouble());

        using HttpResponseMessage missingMetricResponse = await client.GetAsync("/api/readings?minValue=450");
        Assert.Equal(HttpStatusCode.BadRequest, missingMetricResponse.StatusCode);

        using HttpResponseMessage booleanRangeResponse = await client.GetAsync(
            "/api/readings?metricKey=motionDetected&minValue=0"
        );
        Assert.Equal(HttpStatusCode.BadRequest, booleanRangeResponse.StatusCode);
    }

    [Fact]
    public async Task RequestValidationReturnsFieldSpecificErrorsForTheSelectedEndpoint()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage rangeResponse = await client.GetAsync(
            "/api/readings?from=2026-11-20T10%3A30%3A00Z&to=2026-11-20T10%3A00%3A00Z"
        );

        Assert.Equal(HttpStatusCode.BadRequest, rangeResponse.StatusCode);
        using JsonDocument rangeDocument = JsonDocument.Parse(await rangeResponse.Content.ReadAsStringAsync());
        JsonElement rangeErrors = rangeDocument.RootElement.GetProperty("errors");
        Assert.Contains("to", rangeErrors.EnumerateObject().Select(error => error.Name));

        using HttpResponseMessage pageResponse = await client.GetAsync("/api/readings?page=2147483647&pageSize=100");

        Assert.Equal(HttpStatusCode.BadRequest, pageResponse.StatusCode);
        using JsonDocument pageDocument = JsonDocument.Parse(await pageResponse.Content.ReadAsStringAsync());
        JsonElement pageErrors = pageDocument.RootElement.GetProperty("errors");
        Assert.Contains("page", pageErrors.EnumerateObject().Select(error => error.Name));

        using HttpResponseMessage sortResponse = await client.GetAsync("/api/readings?sortBy=invalid&sortDirection=up");
        Assert.Equal(HttpStatusCode.BadRequest, sortResponse.StatusCode);
        using JsonDocument sortDocument = JsonDocument.Parse(await sortResponse.Content.ReadAsStringAsync());
        JsonElement sortErrors = sortDocument.RootElement.GetProperty("errors");
        Assert.Contains("sortBy", sortErrors.EnumerateObject().Select(error => error.Name));
        Assert.Contains("sortDirection", sortErrors.EnumerateObject().Select(error => error.Name));

        using HttpResponseMessage bucketResponse = await client.GetAsync(
            "/api/aggregations/by-time?bucket=week&limit=0"
        );

        Assert.Equal(HttpStatusCode.BadRequest, bucketResponse.StatusCode);
        using JsonDocument bucketDocument = JsonDocument.Parse(await bucketResponse.Content.ReadAsStringAsync());
        JsonElement bucketErrors = bucketDocument.RootElement.GetProperty("errors");
        Assert.Contains("limit", bucketErrors.EnumerateObject().Select(error => error.Name));
        Assert.Contains("bucket", bucketErrors.EnumerateObject().Select(error => error.Name));
    }

    [Fact]
    public async Task InvalidEnumLikeQueryValuesReturnValidationProblem()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        (string Url, string Field)[] cases =
        [
            ("/api/readings?metricKey=invalid", "metricKey"),
            ("/api/readings?sortBy=invalid", "sortBy"),
            ("/api/readings?sortDirection=up", "sortDirection"),
            ("/api/aggregations/by-time?bucket=week", "bucket"),
        ];

        foreach ((string url, string field) in cases)
        {
            using HttpResponseMessage response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            JsonElement errors = document.RootElement.GetProperty("errors");
            Assert.Contains(errors.EnumerateObject(), error => error.Name == field);
        }
    }

    [Fact]
    public async Task MissingPayloadEnvelopeReturnsEmptyPayload()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        IDbContextFactory<ApplicationDbContext> contextFactory = fixture.Factory.Services.GetRequiredService<
            IDbContextFactory<ApplicationDbContext>
        >();
        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync();
        Reading reading = new()
        {
            Id = Guid.NewGuid(),
            Source = "weakapp",
            SourceMessageId = "missing-payload-review-test",
            ItemIndex = 0,
            Type = "rainfall",
            Name = "Missing Payload",
            RawRecord = """{"type":"rainfall","name":"Missing Payload"}""",
            CapturedAt = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero),
            ProcessorReceivedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Readings.Add(reading);
        await db.SaveChangesAsync();

        try
        {
            using HttpResponseMessage response = await client.GetAsync(
                "/api/readings?name=Missing%20Payload&pageSize=10"
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            JsonElement item = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Object, item.GetProperty("payload").ValueKind);
            Assert.Empty(item.GetProperty("payload").EnumerateObject());
        }
        finally
        {
            db.Readings.Remove(reading);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task LongFilterStringsAreAllowedAsLiteralLookupValues()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        string name = new('x', 201);
        using HttpResponseMessage response = await client.GetAsync($"/api/readings?name={name}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, document.RootElement.GetProperty("totalCount").GetInt64());
    }

    [Fact]
    public async Task LatestEndpointReturnsLatestReadingPerSourceLocationAndType()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/api/readings/latest?metricKey=co2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement items = document.RootElement;

        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("Garage", items[0].GetProperty("name").GetString());
        Assert.Equal("Office", items[1].GetProperty("name").GetString());
        Assert.Equal(500, items[1].GetProperty("payload").GetProperty("co2").GetDouble());

        using HttpResponseMessage boundedResponse = await client.GetAsync(
            "/api/readings/latest?metricKey=co2&from=2026-11-20T10%3A15%3A00Z&to=2026-11-20T10%3A30%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, boundedResponse.StatusCode);
        using JsonDocument boundedDocument = JsonDocument.Parse(await boundedResponse.Content.ReadAsStringAsync());
        Assert.Equal(2, boundedDocument.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task LocationAndTimeAggregationsKeepNumericAndBooleanStatisticsSeparate()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage locationResponse = await client.GetAsync(
            "/api/aggregations/by-location?metricKey=co2&from=2026-11-20T10%3A00%3A00Z&to=2026-11-21T10%3A00%3A00Z"
        );

        string locationBody = await locationResponse.Content.ReadAsStringAsync();
        Assert.True(locationResponse.StatusCode == HttpStatusCode.OK, locationBody);
        using JsonDocument locationDocument = JsonDocument.Parse(locationBody);
        JsonElement office = locationDocument
            .RootElement.EnumerateArray()
            .Single(result => result.GetProperty("name").GetString() == "Office");
        Assert.True(office.GetProperty("count").GetInt64() == 2, locationDocument.RootElement.GetRawText());
        Assert.Equal(450, office.GetProperty("average").GetDouble());
        Assert.Equal(JsonValueKind.Null, office.GetProperty("trueCount").ValueKind);

        using HttpResponseMessage countOnlyResponse = await client.GetAsync(
            "/api/aggregations/by-location?from=2026-11-20T10%3A00%3A00Z&to=2026-11-21T10%3A00%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, countOnlyResponse.StatusCode);
        using JsonDocument countOnlyDocument = JsonDocument.Parse(await countOnlyResponse.Content.ReadAsStringAsync());
        JsonElement officeCount = countOnlyDocument
            .RootElement.EnumerateArray()
            .Single(result => result.GetProperty("name").GetString() == "Office");
        Assert.Equal(4, officeCount.GetProperty("count").GetInt64());
        Assert.Equal(JsonValueKind.Null, officeCount.GetProperty("average").ValueKind);

        using HttpResponseMessage timeResponse = await client.GetAsync(
            "/api/aggregations/by-time?metricKey=co2&bucket=hour&from=2026-11-20T10%3A00%3A00Z&to=2026-11-20T10%3A30%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, timeResponse.StatusCode);
        using JsonDocument timeDocument = JsonDocument.Parse(await timeResponse.Content.ReadAsStringAsync());
        JsonElement hour = Assert.Single(timeDocument.RootElement.EnumerateArray());
        Assert.Equal(3, hour.GetProperty("count").GetInt64());
        Assert.Equal(500, hour.GetProperty("average").GetDouble());

        using HttpResponseMessage booleanResponse = await client.GetAsync(
            "/api/aggregations/by-type?metricKey=motionDetected&from=2026-11-20T10%3A00%3A00Z&to=2026-11-21T10%3A00%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, booleanResponse.StatusCode);
        using JsonDocument booleanDocument = JsonDocument.Parse(await booleanResponse.Content.ReadAsStringAsync());
        JsonElement motion = Assert.Single(booleanDocument.RootElement.EnumerateArray());
        Assert.Equal(1, motion.GetProperty("trueCount").GetInt64());
        Assert.Equal(1, motion.GetProperty("falseCount").GetInt64());
        Assert.Equal(0.5, motion.GetProperty("trueRate").GetDouble());
        Assert.Equal(JsonValueKind.Null, motion.GetProperty("average").ValueKind);
    }

    [Fact]
    public async Task GraphQlUsesTypedKnownPayloadAndUnknownFallback()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        const string query = """
            query {
              readingType: __type(name: "Reading") { name }
              pageType: __type(name: "ReadingPage") { name }
              aggregationType: __type(name: "ReadingAggregation") { name }
              readings(filter: { metricKey: CO2 }) {
                totalCount
                items {
                  type
                  payload {
                    __typename
                    ... on AirQualityPayload { co2 pm25 humidity }
                  }
                }
              }
              paginated: readings(filter: { type: "air_quality" }, page: 1, pageSize: 1) {
                totalCount
                items { name }
              }
              locationAggregations: aggregationsByLocation(
                filter: { metricKey: CO2, from: "2026-11-20T10:00:00Z", to: "2026-11-21T10:00:00Z" }
              ) {
                name
                metricKey
                count
                average
                trueCount
              }
              latestMotionReadings: latestReadings(filter: { type: "motion" }) {
                name
                payload {
                  __typename
                  ... on MotionPayload { motionDetected }
                }
              }
              unknownReadings: readings(filter: { type: "rainfall" }) {
                items {
                  payload {
                    __typename
                    ... on UnknownPayload { type json }
                  }
                }
              }
            }
            """;

        using HttpResponseMessage response = await PostGraphQlAsync(client, query);
        string responseBody = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, responseBody);
        using JsonDocument document = JsonDocument.Parse(responseBody);
        JsonElement root = document.RootElement;
        Assert.False(root.TryGetProperty("errors", out JsonElement graphQlErrors), graphQlErrors.ToString());
        Assert.Equal("Reading", root.GetProperty("data").GetProperty("readingType").GetProperty("name").GetString());
        Assert.Equal("ReadingPage", root.GetProperty("data").GetProperty("pageType").GetProperty("name").GetString());
        Assert.Equal(
            "ReadingAggregation",
            root.GetProperty("data").GetProperty("aggregationType").GetProperty("name").GetString()
        );

        JsonElement knownItems = root.GetProperty("data").GetProperty("readings").GetProperty("items");
        Assert.Equal(3, knownItems.GetArrayLength());
        Assert.Equal("AirQualityPayload", knownItems[0].GetProperty("payload").GetProperty("__typename").GetString());
        Assert.True(knownItems[0].GetProperty("payload").TryGetProperty("co2", out _));

        JsonElement paginated = root.GetProperty("data").GetProperty("paginated");
        Assert.Equal(3, paginated.GetProperty("totalCount").GetInt64());
        Assert.Single(paginated.GetProperty("items").EnumerateArray());
        Assert.Equal("Garage", paginated.GetProperty("items")[0].GetProperty("name").GetString());

        JsonElement officeAggregation = root.GetProperty("data")
            .GetProperty("locationAggregations")
            .EnumerateArray()
            .Single(result => result.GetProperty("name").GetString() == "Office");
        Assert.Equal("CO2", officeAggregation.GetProperty("metricKey").GetString());
        Assert.Equal(2, officeAggregation.GetProperty("count").GetInt64());
        Assert.Equal(450, officeAggregation.GetProperty("average").GetDouble());
        Assert.Equal(JsonValueKind.Null, officeAggregation.GetProperty("trueCount").ValueKind);

        JsonElement latestMotionReadings = root.GetProperty("data").GetProperty("latestMotionReadings");
        Assert.Equal(2, latestMotionReadings.GetArrayLength());
        JsonElement motionPayload = latestMotionReadings[0].GetProperty("payload");
        Assert.Equal("MotionPayload", motionPayload.GetProperty("__typename").GetString());
        Assert.True(motionPayload.GetProperty("motionDetected").ValueKind is JsonValueKind.True or JsonValueKind.False);

        JsonElement unknownItem = root.GetProperty("data").GetProperty("unknownReadings").GetProperty("items")[0];
        Assert.Equal("UnknownPayload", unknownItem.GetProperty("payload").GetProperty("__typename").GetString());
        Assert.Equal("rainfall", unknownItem.GetProperty("payload").GetProperty("type").GetString());
        using JsonDocument unknownPayload = JsonDocument.Parse(
            unknownItem.GetProperty("payload").GetProperty("json").GetString()!
        );
        Assert.Equal(1.25, unknownPayload.RootElement.GetProperty("millimeters").GetDouble());
    }

    [Fact]
    public async Task GraphQlLatestValuesReturnsMetricSpecificProjection()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        const string query = """
            query {
              latestValues(metricKey: CO2, limit: 10) {
                readingId
                source
                name
                locationName
                type
                metricKey
                capturedAt
                numericValue
                booleanValue
              }
            }
            """;

        using HttpResponseMessage response = await PostGraphQlAsync(client, query);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.TryGetProperty("errors", out _));

        JsonElement values = document.RootElement.GetProperty("data").GetProperty("latestValues");
        Assert.Equal(2, values.GetArrayLength());
        JsonElement garage = values[0];
        Assert.Equal("Garage", garage.GetProperty("name").GetString());
        Assert.Equal("co2", garage.GetProperty("metricKey").GetString());
        Assert.Equal(600, garage.GetProperty("numericValue").GetDouble());
        Assert.Equal(JsonValueKind.Null, garage.GetProperty("booleanValue").ValueKind);

        JsonElement office = values[1];
        Assert.Equal("Office", office.GetProperty("name").GetString());
        Assert.Equal(500, office.GetProperty("numericValue").GetDouble());
    }

    [Fact]
    public async Task GraphQlRejectsNumericRangeWithoutMetricKey()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        const string query = "query { readings(filter: { minValue: 100 }) { totalCount } }";

        using HttpResponseMessage response = await PostGraphQlAsync(client, query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement error = Assert.Single(document.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Contains(
            "metric key is required",
            error.GetProperty("message").GetString(),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Equal("BAD_USER_INPUT", error.GetProperty("extensions").GetProperty("code").GetString());
    }

    [Fact]
    public async Task MalformedScalarQueryValuesReturnBadRequests()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        string[] urls =
        [
            "/api/readings?from=not-a-date",
            "/api/readings?minValue=not-a-number",
            "/api/readings?page=not-an-integer",
        ];

        foreach (string url in urls)
        {
            using HttpResponseMessage response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(400, document.RootElement.GetProperty("status").GetInt32());
            Assert.False(document.RootElement.TryGetProperty("detail", out _));
        }
    }

    [Fact]
    public async Task OpenApiDocumentsEndpointSpecificTypedQueryParameters()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage openApiResponse = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await openApiResponse.Content.ReadAsStringAsync());
        JsonElement paths = document.RootElement.GetProperty("paths");

        JsonElement readingParameters = paths.GetProperty("/api/readings").GetProperty("get").GetProperty("parameters");
        Assert.DoesNotContain(readingParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "bucket"
        );

        JsonElement fromParameter = Assert.Single(readingParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "from"
        );
        Assert.Equal("string", fromParameter.GetProperty("schema").GetProperty("type").GetString());
        Assert.Equal("date-time", fromParameter.GetProperty("schema").GetProperty("format").GetString());

        JsonElement pageParameter = Assert.Single(readingParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "page"
        );
        Assert.Contains(
            "integer",
            pageParameter.GetProperty("schema").GetProperty("type").EnumerateArray().Select(value => value.GetString())
        );

        JsonElement metricParameter = Assert.Single(readingParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "metricKey"
        );
        JsonElement metricSchema = ResolveParameterSchema(document, metricParameter);
        Assert.Equal("string", metricSchema.GetProperty("type").GetString());
        Assert.Contains("co2", metricSchema.GetProperty("enum").EnumerateArray().Select(value => value.GetString()));

        JsonElement sortParameter = Assert.Single(readingParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "sortBy"
        );
        JsonElement sortSchema = ResolveParameterSchema(document, sortParameter);
        Assert.Equal("string", sortSchema.GetProperty("type").GetString());

        JsonElement latestParameters = paths
            .GetProperty("/api/readings/latest")
            .GetProperty("get")
            .GetProperty("parameters");
        Assert.Contains(latestParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "limit"
        );
        Assert.DoesNotContain(latestParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "page"
        );
        JsonElement limitParameter = Assert.Single(latestParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "limit"
        );
        Assert.Contains(
            "integer",
            limitParameter.GetProperty("schema").GetProperty("type").EnumerateArray().Select(value => value.GetString())
        );

        JsonElement locationParameters = paths
            .GetProperty("/api/aggregations/by-location")
            .GetProperty("get")
            .GetProperty("parameters");
        Assert.DoesNotContain(locationParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "bucket"
        );

        JsonElement timeParameters = paths
            .GetProperty("/api/aggregations/by-time")
            .GetProperty("get")
            .GetProperty("parameters");
        JsonElement bucketParameter = Assert.Single(timeParameters.EnumerateArray(), parameter =>
            parameter.GetProperty("name").GetString() == "bucket"
        );
        JsonElement bucketSchema = ResolveParameterSchema(document, bucketParameter);
        Assert.Equal("string", bucketSchema.GetProperty("type").GetString());
        Assert.Contains("minute", bucketSchema.GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
    }

    [Fact]
    public async Task ResultLimitsAndPaginationOffsetsAreBounded()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        (string Url, string Field)[] cases =
        [
            ("/api/readings/latest?limit=0", "limit"),
            ("/api/aggregations/by-location?limit=1001", "limit"),
            ("/api/readings?page=10002&pageSize=100", "page"),
        ];

        foreach ((string url, string field) in cases)
        {
            using HttpResponseMessage response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            JsonElement errors = document.RootElement.GetProperty("errors");
            Assert.Contains(errors.EnumerateObject(), error => error.Name == field);
        }

        using HttpResponseMessage validResponse = await client.GetAsync(
            "/api/aggregations/by-time?bucket=minute&metricKey=co2&from=2026-11-20T10%3A00%3A00Z&to=2026-11-20T10%3A30%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);

        using HttpResponseMessage latestResponse = await client.GetAsync("/api/readings/latest?metricKey=co2&limit=1");
        Assert.Equal(HttpStatusCode.OK, latestResponse.StatusCode);
        using JsonDocument latestDocument = JsonDocument.Parse(await latestResponse.Content.ReadAsStringAsync());
        Assert.Single(latestDocument.RootElement.EnumerateArray());

        using HttpResponseMessage aggregationResponse = await client.GetAsync(
            "/api/aggregations/by-location?metricKey=co2&limit=1&from=2026-11-20T10%3A00%3A00Z&to=2026-11-21T10%3A00%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, aggregationResponse.StatusCode);
        using JsonDocument aggregationDocument = JsonDocument.Parse(
            await aggregationResponse.Content.ReadAsStringAsync()
        );
        Assert.Single(aggregationDocument.RootElement.EnumerateArray());

        using HttpResponseMessage dayResponse = await client.GetAsync(
            "/api/aggregations/by-time?bucket=day&metricKey=co2&limit=1&from=2026-11-20T10%3A00%3A00Z&to=2026-11-21T10%3A00%3A00Z"
        );
        Assert.Equal(HttpStatusCode.OK, dayResponse.StatusCode);
    }

    [Fact]
    public async Task GraphQlValidationErrorsAreStructuredAndScalarFailuresAreBadInput()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage validationResponse = await PostGraphQlAsync(
            client,
            "query { readings(page: 0, pageSize: 0) { totalCount } }"
        );

        Assert.Equal(HttpStatusCode.OK, validationResponse.StatusCode);
        using JsonDocument validationDocument = JsonDocument.Parse(
            await validationResponse.Content.ReadAsStringAsync()
        );
        JsonElement validationError = Assert.Single(
            validationDocument.RootElement.GetProperty("errors").EnumerateArray()
        );
        Assert.Equal("BAD_USER_INPUT", validationError.GetProperty("extensions").GetProperty("code").GetString());
        JsonElement validationErrors = validationError.GetProperty("extensions").GetProperty("validationErrors");
        Assert.Contains(validationErrors.EnumerateArray(), error =>
            string.Equals(error.GetProperty("propertyName").GetString(), "page", StringComparison.OrdinalIgnoreCase)
        );

        using HttpResponseMessage scalarResponse = await PostGraphQlAsync(
            client,
            "query { readings(filter: { from: \"not-a-date\" }) { totalCount } }"
        );
        using JsonDocument scalarDocument = JsonDocument.Parse(await scalarResponse.Content.ReadAsStringAsync());
        JsonElement scalarError = Assert.Single(scalarDocument.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Equal("BAD_USER_INPUT", scalarError.GetProperty("extensions").GetProperty("code").GetString());
    }

    [Fact]
    public async Task GraphQlRejectsExcessiveAliasFanOut()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        string fields = string.Join(
            " ",
            Enumerable.Range(0, 25).Select(index => $"a{index}:readings(page: 1, pageSize: 1) {{ totalCount }}")
        );

        using HttpResponseMessage response = await PostGraphQlAsync(client, $"query {{ {fields} }}");
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.True(
            document.RootElement.TryGetProperty("errors", out JsonElement errors),
            await response.Content.ReadAsStringAsync()
        );
        Assert.NotEmpty(errors.EnumerateArray());
        Assert.False(document.RootElement.TryGetProperty("data", out _));
    }

    [Fact]
    public async Task GraphQlLimitsAreValidated()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        string[] queries =
        [
            "query { latestReadings(limit: 0) { id } }",
            "query { latestValues(metricKey: CO2, limit: 0) { readingId } }",
            "query { aggregationsByLocation(limit: 1001) { name } }",
        ];

        foreach (string query in queries)
        {
            using HttpResponseMessage response = await PostGraphQlAsync(client, query);
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            JsonElement error = Assert.Single(document.RootElement.GetProperty("errors").EnumerateArray());
            Assert.Equal("BAD_USER_INPUT", error.GetProperty("extensions").GetProperty("code").GetString());
        }

        using HttpResponseMessage validResponse = await PostGraphQlAsync(
            client,
            """
            query {
              latestReadings(limit: 1) { id }
              aggregationsByLocation(
                filter: { from: "2026-11-20T10:00:00Z", to: "2026-11-21T10:00:00Z" }
                limit: 1
              ) { name }
            }
            """
        );
        using JsonDocument validDocument = JsonDocument.Parse(await validResponse.Content.ReadAsStringAsync());
        Assert.False(validDocument.RootElement.TryGetProperty("errors", out _));
        Assert.Single(validDocument.RootElement.GetProperty("data").GetProperty("latestReadings").EnumerateArray());
        Assert.Single(
            validDocument.RootElement.GetProperty("data").GetProperty("aggregationsByLocation").EnumerateArray()
        );
    }

    [Fact]
    public async Task ExtremeStoredJsonNumbersDoNotAbortMetricQueries()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        IDbContextFactory<ApplicationDbContext> contextFactory = fixture.Factory.Services.GetRequiredService<
            IDbContextFactory<ApplicationDbContext>
        >();
        await using ApplicationDbContext db = await contextFactory.CreateDbContextAsync();
        Reading reading = new()
        {
            Id = Guid.NewGuid(),
            Source = "weakapp",
            SourceMessageId = "extreme-number-review-test",
            ItemIndex = 0,
            Type = "air_quality",
            Name = "Extreme Number",
            RawRecord = """
                {"type":"air_quality","name":"Extreme Number","payload":{"co2":1e400,"pm25":1,"humidity":1}}
                """,
            CapturedAt = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero),
            ProcessorReceivedAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Readings.Add(reading);
        await db.SaveChangesAsync();

        try
        {
            using HttpResponseMessage readingsResponse = await client.GetAsync(
                "/api/readings?metricKey=co2&minValue=0&pageSize=100"
            );
            Assert.Equal(HttpStatusCode.OK, readingsResponse.StatusCode);

            using HttpResponseMessage metricResponse = await client.GetAsync(
                "/api/readings?metricKey=co2&pageSize=100"
            );
            Assert.Equal(HttpStatusCode.OK, metricResponse.StatusCode);
            using JsonDocument metricDocument = JsonDocument.Parse(await metricResponse.Content.ReadAsStringAsync());
            Assert.Equal(3, metricDocument.RootElement.GetProperty("totalCount").GetInt64());

            using HttpResponseMessage aggregationResponse = await client.GetAsync(
                "/api/aggregations/by-location?metricKey=co2&limit=100&from=2026-11-20T10%3A00%3A00Z&to=2026-11-20T11%3A00%3A00Z"
            );
            Assert.Equal(HttpStatusCode.OK, aggregationResponse.StatusCode);
            using JsonDocument aggregationDocument = JsonDocument.Parse(
                await aggregationResponse.Content.ReadAsStringAsync()
            );
            Assert.DoesNotContain(aggregationDocument.RootElement.EnumerateArray(), item =>
                item.GetProperty("name").GetString() == "Extreme Number"
            );

            using HttpResponseMessage graphQlResponse = await PostGraphQlAsync(
                client,
                "query { readings(filter: { metricKey: CO2 }, pageSize: 100) { totalCount } }"
            );
            Assert.Equal(HttpStatusCode.OK, graphQlResponse.StatusCode);
            using JsonDocument graphQlDocument = JsonDocument.Parse(await graphQlResponse.Content.ReadAsStringAsync());
            Assert.False(graphQlDocument.RootElement.TryGetProperty("errors", out _));
            Assert.Equal(
                3,
                graphQlDocument
                    .RootElement.GetProperty("data")
                    .GetProperty("readings")
                    .GetProperty("totalCount")
                    .GetInt64()
            );
        }
        finally
        {
            db.Readings.Remove(reading);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task HealthEndpointChecksDatabaseConnectivity()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/api/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("healthy", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("connected", document.RootElement.GetProperty("database").GetString());
    }

    [Fact]
    public async Task DevelopmentApiDocumentationEndpointsAreAvailable()
    {
        using HttpClient client = fixture.Factory.CreateClient();
        using HttpResponseMessage swaggerResponse = await client.GetAsync("/swagger");
        using HttpResponseMessage graphqlResponse = await client.GetAsync("/graphql");

        Assert.Equal(HttpStatusCode.OK, swaggerResponse.StatusCode);
        Assert.Contains(
            "openapi",
            await swaggerResponse.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase
        );
        Assert.Equal(HttpStatusCode.OK, graphqlResponse.StatusCode);
        Assert.Equal("text/html", graphqlResponse.Content.Headers.ContentType?.MediaType);
    }

    private static JsonElement ResolveParameterSchema(JsonDocument document, JsonElement parameter)
    {
        JsonElement schema = parameter.GetProperty("schema");
        if (!schema.TryGetProperty("$ref", out JsonElement reference))
        {
            return schema;
        }

        string schemaName = reference.GetString()!.Split('/').Last();
        return document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(schemaName);
    }

    private static async Task<HttpResponseMessage> PostGraphQlAsync(HttpClient client, string query)
    {
        using StringContent content = new(JsonSerializer.Serialize(new { query }), Encoding.UTF8, "application/json");
        return await client.PostAsync("/graphql", content);
    }
}
