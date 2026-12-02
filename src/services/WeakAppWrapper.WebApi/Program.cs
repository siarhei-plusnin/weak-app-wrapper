using FluentValidation;
using WeakAppWrapper.Persistence.Infrastructure.Persistence;
using WeakAppWrapper.WebApi.Api;
using WeakAppWrapper.WebApi.Api.Endpoints;
using WeakAppWrapper.WebApi.GraphQL;
using WeakAppWrapper.WebApi.GraphQL.Types;
using WeakAppWrapper.WebApi.Infrastructure;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi(options =>
{
    options.AddSchemaTransformer<ReadingQuerySchemaTransformer>();
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string is required");

builder.Services.AddWeakAppPersistence(connectionString);
builder.Services.AddValidatorsFromAssemblyContaining<ReadingFilterValidator>();
builder.Services.AddSingleton(TimeProvider.System);
builder
    .Services.AddGraphQLServer()
    .ModifyRequestOptions(options => options.IncludeExceptionDetails = builder.Environment.IsDevelopment())
    .AddCostAnalyzer()
    .ModifyCostOptions(options =>
    {
        options.EnforceCostLimits = true;
        options.SkipAnalyzer = false;
        options.ApplyCostDefaults = true;
        options.DefaultResolverCost = 1;
        options.MaxFieldCost = 200;
        options.MaxTypeCost = 10_000;
    })
    .AddErrorFilter<GraphQLErrorFilter>()
    .AddQueryType<ReadingQuery>()
    .AddTypeExtension<AggregationQuery>()
    .AddType<ReadingGraphType>()
    .AddType<ReadingPayloadUnionType>()
    .AddType<AirQualityPayloadType>()
    .AddType<EnergyPayloadType>()
    .AddType<MotionPayloadType>()
    .AddType<UnknownPayloadType>()
    .AddType<MetricKeyType>()
    .AddType<ReadingSortFieldType>()
    .AddType<ReadingSortDirectionType>()
    .AddType<TimeBucketType>();

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseHttpsRedirection();
RouteGroupBuilder api = app.MapGroup("/api");
api.MapReadingEndpoints();
api.MapAggregationEndpoints();
api.MapHealthEndpoint();
app.MapGraphQL("/graphql");

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapGet("/swagger", () => Results.Redirect("/openapi/v1.json")).ExcludeFromDescription();
}

app.Run();
