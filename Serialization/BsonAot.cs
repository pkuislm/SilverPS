using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace SilverPalace.Serialization;

internal static class BsonAot
{
    private static int _configured;

    internal static void ConfigureDefaults()
    {
        if (Interlocked.Exchange(ref _configured, 1) != 0)
            return;

        // The driver's default List<object>/ExpandoObject providers construct generic
        // serializers via reflection even when reading an ordinary BsonDocument (including
        // the SDAM hello handshake).
        BsonDefaults.DynamicArraySerializer = BsonArraySerializer.Instance;
        BsonDefaults.DynamicDocumentSerializer = BsonDocumentSerializer.Instance;
        TryRegister<string>(new StringSerializer());
        TryRegister<bool>(new BooleanSerializer());
        TryRegister<int>(new Int32Serializer());
        TryRegister<long>(new Int64Serializer());
        TryRegister<uint>(new UInt32Serializer());
        TryRegister<ulong>(new UInt64Serializer());
        TryRegister<float>(new SingleSerializer());
        TryRegister<double>(new DoubleSerializer());
        TryRegister<decimal>(new DecimalSerializer());
        TryRegister<byte>(new ByteSerializer());
        TryRegister<short>(new Int16Serializer());
        TryRegister<ushort>(new UInt16Serializer());
        TryRegister<ObjectId>(new ObjectIdSerializer());
        TryRegister<DateTime>(new DateTimeSerializer());
        TryRegister<byte[]>(new ByteArraySerializer());
    }

    private static void TryRegister<T>(IBsonSerializer<T> serializer)
    {
        try { BsonSerializer.RegisterSerializer(serializer); }
        catch (BsonSerializationException) { }
    }
}
