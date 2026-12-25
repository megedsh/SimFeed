using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimFeed.Contracts
{
    /// <summary>Three numbers in a fixed order, as a JSON array. The order is only known here.</summary>
    public abstract class ThreeNumbersConverter<T> : JsonConverter<T> where T : class
    {
        protected abstract string Order { get; }
        protected abstract T Create(double first, double second, double third);
        protected abstract (double, double, double) Values(T value);

        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var numbers = new double[3];
            var count = 0;
            if (reader.TokenType != JsonTokenType.StartArray) throw Wrong();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (count == 3 || reader.TokenType != JsonTokenType.Number) throw Wrong();
                numbers[count++] = reader.GetDouble();
            }
            return count == 3 ? Create(numbers[0], numbers[1], numbers[2]) : throw Wrong();
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            var (first, second, third) = Values(value);
            writer.WriteStartArray();
            writer.WriteNumberValue(first);
            writer.WriteNumberValue(second);
            writer.WriteNumberValue(third);
            writer.WriteEndArray();
        }

        JsonException Wrong() => new JsonException($"Expected three numbers: {Order}.");
    }

    /// <summary>The order of GeoJSON (RFC 7946): longitude comes first.</summary>
    public sealed class GeoPositionConverter : ThreeNumbersConverter<GeoPosition>
    {
        protected override string Order => "[longitude, latitude, altitude]";
        protected override GeoPosition Create(double first, double second, double third) => new GeoPosition(latitude: second, longitude: first, altitude: third);
        protected override (double, double, double) Values(GeoPosition p) => (p.Longitude, p.Latitude, p.Altitude);
    }

    public sealed class EnuVectorConverter : ThreeNumbersConverter<EnuVector>
    {
        protected override string Order => "[east, north, up]";
        protected override EnuVector Create(double first, double second, double third) => new EnuVector(first, second, third);
        protected override (double, double, double) Values(EnuVector v) => (v.East, v.North, v.Up);
    }
}
