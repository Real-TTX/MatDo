using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatDo.Domain.Records;

/// <summary>
/// The JSON of the records (ThixDo docs/FORMAT.md): camelCase, no nulls written, the umlauts as they are, indented. A file of a folder list, an item of
/// the general sync of MatCloud (app <c>do</c>) and a body of MatDo's app API are this JSON. The contracts come from the source-generated
/// <see cref="RecordJsonContext"/>, not from reflection: the desktop app publishes trimmed and the package is trimmable.
/// </summary>
public static class RecordFormat
{
    /// <summary>The version of the format this package writes: a record of a higher one is shown but not written.</summary>
    public const int FormatVersion = 1;

    /// <summary>The options of the format (read only; <c>new JsonSerializerOptions(RecordFormat.Options)</c> for a variant, e.g. not indented).</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    /// <summary>A record of a newer format than this package writes (shown, never changed).</summary>
    public static bool IsNewer(ITaskRecord record) => record.FormatVersion > FormatVersion;

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(RecordJsonContext.Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        options.MakeReadOnly();
        return options;
    }
}

/// <summary>The source-generated JSON contracts of the records (<see cref="RecordFormat.Options"/>).</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(TaskProject))]
[JsonSerializable(typeof(TaskLabel))]
[JsonSerializable(typeof(TaskItem))]
[JsonSerializable(typeof(ListSettings))]
[JsonSerializable(typeof(List<TaskProject>))]
[JsonSerializable(typeof(List<TaskLabel>))]
[JsonSerializable(typeof(List<TaskItem>))]
public sealed partial class RecordJsonContext : JsonSerializerContext;
