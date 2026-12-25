using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using SimFeed.Contracts;

namespace SimFeed.Tools;

public static class TypeScriptWriter
{
    /// <summary>Types that are arrays in JSON, with the order of their numbers.</summary>
    static readonly Dictionary<Type, string[]> Arrays = new()
    {
        [typeof(GeoPosition)] = ["longitude", "latitude", "altitude"],
        [typeof(EnuVector)] = ["east", "north", "up"],
    };

    public static string Write()
    {
        var assembly = typeof(World).Assembly;
        var docs = XDocument.Load(Path.ChangeExtension(assembly.Location, ".xml")).Descendants("member")
            .ToDictionary(m => m.Attribute("name")!.Value, m => string.Join(" ", (m.Element("summary")?.Value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        var nullability = new NullabilityInfoContext();
        var o = new StringBuilder("// Generated from src/SimFeed.Contracts by tools/ContractGenerator. Do not edit.\n");
        void Comment(string key, string indent)
        {
            if (docs.GetValueOrDefault(key) is { Length: > 0 } text) o.Append($"{indent}/** {text} */\n");
        }
        foreach (var type in assembly.GetExportedTypes().Where(t => !(t.IsAbstract && t.IsSealed)).Where(t => !typeof(JsonConverter).IsAssignableFrom(t)).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            o.Append('\n');
            Comment("T:" + type.FullName, "");
            if (type.IsEnum)
            {
                o.Append($"export type {type.Name} = {string.Join(" | ", Enum.GetNames(type).Select(n => $"'{Camel(n)}'"))};\n");
                continue;
            }
            if (Arrays.GetValueOrDefault(type) is { } names)
            {
                o.Append($"export type {type.Name} = [{string.Join(", ", names.Select(n => n + ": number"))}];\n");
                continue;
            }
            // What a client sends may leave out everything that has a sensible default.
            var sent = type.Name.EndsWith("Request") || type.Name == nameof(PtzMessage);
            o.Append($"export interface {type.Name} {{\n");
            foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(p => p.MetadataToken))
            {
                Comment($"P:{type.FullName}.{p.Name}", "  ");
                var literal = p.Name == "Type" ? type.GetField("TypeName")?.GetRawConstantValue() : null;
                var optional = nullability.Create(p).WriteState == NullabilityState.Nullable || sent && p.PropertyType.IsValueType;
                o.Append($"  {Camel(p.Name)}{(optional ? "?" : "")}: {(literal is null ? TypeName(p.PropertyType) : $"'{literal}'")};\n");
            }
            o.Append("}\n");
        }
        return o.ToString();
    }

    static string Camel(string name) => JsonNamingPolicy.CamelCase.ConvertName(name);

    static string TypeName(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t.IsArray) return TypeName(t.GetElementType()!) + "[]";
        if (t.IsEnum) return t.Name;
        return Type.GetTypeCode(t) switch
        {
            TypeCode.String => "string",
            TypeCode.Boolean => "boolean",
            TypeCode.Double or TypeCode.Single or TypeCode.Int32 or TypeCode.Int64 => "number",
            _ => t == typeof(DateTimeOffset) ? "string" : t.Name,
        };
    }
}
