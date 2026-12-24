using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Configuration;

/// <summary>
///     Stores an instant as UTC ticks so MongoDB can compare or
///     sort the scalar value at the same precision as the relational engines.
/// </summary>
internal sealed class UtcTicksSerializer : StructSerializerBase<DateTimeOffset>
{
    /// <inheritdoc />
    public override DateTimeOffset Deserialize(
        BsonDeserializationContext context,
        BsonDeserializationArgs args
    ) => new(context.Reader.ReadInt64(), TimeSpan.Zero);

    /// <inheritdoc />
    public override void Serialize(
        BsonSerializationContext context,
        BsonSerializationArgs args,
        DateTimeOffset value
    ) => context.Writer.WriteInt64(value.UtcTicks);
}
