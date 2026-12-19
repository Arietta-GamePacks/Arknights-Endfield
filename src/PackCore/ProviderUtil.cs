using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static class PackInfo
{
    public const string Id = "arknights-endfield";
    public const string Version = "1.0.0";
}

public static class ProviderUtil
{

    public static string Param(JsonObject p, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (p[key] is JsonNode node && node.GetValueKind() == JsonValueKind.String)
            {
                string value = node.GetValue<string>()?.Trim() ?? "";
                if (value.Length > 0) return value;
            }
        }
        return "";
    }

    public static int GetInt(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1;

    public static string GetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";
}

public static class ProviderEnvelope
{
    public static string Success(object result)
    {
        var node = JsonSerializer.SerializeToNode(result) ?? new JsonObject();
        return new JsonObject { ["ok"] = true, ["result"] = node }.ToJsonString();
    }

    public static string Error(string code, string message)
        => new JsonObject
        {
            ["ok"] = false,
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        }.ToJsonString();
}
