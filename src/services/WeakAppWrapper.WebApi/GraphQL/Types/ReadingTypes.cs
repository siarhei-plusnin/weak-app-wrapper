using WeakAppWrapper.WebApi.GraphQL.Models;

namespace WeakAppWrapper.WebApi.GraphQL.Types;

public sealed class ReadingGraphType : ObjectType<GraphReading>
{
    protected override void Configure(IObjectTypeDescriptor<GraphReading> descriptor) =>
        descriptor.Field(reading => reading.Payload).Type<ReadingPayloadUnionType>();
}
