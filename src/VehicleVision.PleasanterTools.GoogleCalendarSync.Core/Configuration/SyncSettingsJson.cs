using System.Text.Json;
using System.Text.Json.Serialization;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Core.Configuration;

/// <summary>設定の JSON の読み書き。項目名と列挙の値は camelCase（<c>polling</c>・<c>instanceOnly</c> など）。</summary>
public static class SyncSettingsJson
{
    /// <summary>
    /// 設定用の <see cref="JsonSerializerOptions"/>。未知の項目（綴り・大文字小文字の誤り）と、省略不可の項目への <c>null</c> は、
    /// 黙って無視せずエラーにする。
    /// </summary>
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>JSON から設定を読む。形式が不正なら <see cref="JsonException"/>。内容の検証は <see cref="SyncSettingsValidator"/> で行う。</summary>
    public static SyncSettings Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return JsonSerializer.Deserialize<SyncSettings>(json, Options)
            ?? throw new JsonException("設定が null です。");
    }

    /// <summary>設定を JSON へ書く。</summary>
    public static string Serialize(SyncSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return JsonSerializer.Serialize(settings, Options);
    }

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            // 項目名は大文字小文字も区別する（siteID のような誤りを黙って受け入れない）。
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
