using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace MatDo.Domain.Tests;

/// <summary>
/// The JSON of the records: the source-generated contracts write exactly what the reflection-based JSON of the apps wrote before (MatDo Desktop's
/// LibraryFiles.Options), keep a newer client's fields, and work inside another app's options (a resolver chain, as MatDo Desktop has it).
/// </summary>
public sealed class RecordFormatTests
{
    /// <summary>The options the apps had before the package: reflection, the same settings.</summary>
    private static readonly JsonSerializerOptions Reflection = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    /// <summary>An app's own options with the records' contracts first (MatDo Desktop).</summary>
    private static readonly JsonSerializerOptions Chained = new(Reflection)
    {
        TypeInfoResolver = JsonTypeInfoResolver.Combine(RecordJsonContext.Default, new DefaultJsonTypeInfoResolver()),
    };

    private static readonly DateTimeOffset At = new(2026, 10, 19, 8, 30, 0, TimeSpan.Zero);

    private static TaskItem Task() => new()
    {
        Id = "t1",
        Revision = 3,
        UpdatedAt = At,
        UpdatedBy = "PC",
        CreatedAt = At,
        ProjectId = "inbox",
        SectionId = "s1",
        Content = "Müll rausbringen",
        Description = "<b>& \"so\"</b>",
        Priority = 2,
        DueDate = new DateOnly(2026, 10, 20),
        DueTime = new TimeOnly(18, 0),
        Recurrence = "w:1:2",
        RecurrenceText = "jeden Dienstag",
        DeadlineDate = new DateOnly(2026, 10, 23),
        Labels = ["l1"],
        Comments = [new TaskComment { Id = "c1", Author = "Ich", Text = "ok", CreatedAt = At }],
        Completions = [new TaskCompletion { Id = "k1", At = At, By = "PC", DueDate = new DateOnly(2026, 10, 13), NextDue = new DateOnly(2026, 10, 20) }],
    };

    private static TaskProject Project() => new()
    {
        Id = "p1",
        Revision = 1,
        UpdatedAt = At,
        UpdatedBy = "PC",
        Name = "Haus und Garten",
        Color = "#299438",
        IsFavorite = true,
        Sections = [new ProjectSection { Id = "s1", Name = "Planung", SortOrder = 1 }],
        View = ProjectViews.Board,
    };

    private static TaskLabel Label() => new() { Id = "l1", Revision = 1, UpdatedAt = At, UpdatedBy = "PC", Name = "einkauf", Color = "#d03d33" };

    [Fact]
    public void The_records_are_written_as_with_reflection()
    {
        Assert.Equal(JsonSerializer.Serialize(Task(), Reflection), JsonSerializer.Serialize(Task(), RecordFormat.Options));
        Assert.Equal(JsonSerializer.Serialize(Project(), Reflection), JsonSerializer.Serialize(Project(), RecordFormat.Options));
        Assert.Equal(JsonSerializer.Serialize(Label(), Reflection), JsonSerializer.Serialize(Label(), RecordFormat.Options));
        Assert.Equal(JsonSerializer.Serialize(ListSettings.Default, Reflection), JsonSerializer.Serialize(ListSettings.Default, RecordFormat.Options));
        Assert.Equal(JsonSerializer.Serialize(Task(), Reflection), JsonSerializer.Serialize(Task(), Chained));
    }

    [Fact]
    public void A_time_is_hours_and_minutes_and_nulls_are_left_out()
    {
        var json = JsonNode.Parse(JsonSerializer.Serialize(Task() with { ParentId = null }, RecordFormat.Options))!.AsObject();
        Assert.Equal("18:00", (string?)json["dueTime"]);
        Assert.Equal("2026-10-20", (string?)json["dueDate"]);
        Assert.False(json.ContainsKey("parentId"));
        Assert.False(json.ContainsKey("isRepeating"));
    }

    [Theory]
    [InlineData(typeof(TaskItem), """{"id":"t","content":"x","futureField":{"a":1},"labels":[]}""")]
    [InlineData(typeof(TaskProject), """{"id":"p","name":"x","futureField":[1,2],"sections":[{"id":"s","name":"A","newer":true}]}""")]
    [InlineData(typeof(TaskLabel), """{"id":"l","name":"x","futureField":"y"}""")]
    [InlineData(typeof(ListSettings), """{"id":"settings","keywords":{"project":["Projekt"]},"futureField":2}""")]
    public void A_newer_clients_fields_survive(Type type, string json)
    {
        foreach (var options in new[] { RecordFormat.Options, Chained })
        {
            var record = JsonSerializer.Deserialize(json, type, options);
            var back = JsonNode.Parse(JsonSerializer.Serialize(record, type, options))!.AsObject();
            Assert.NotNull(back["futureField"]);
            if (type == typeof(TaskProject))
            {
                Assert.True((bool)back["sections"]![0]!["newer"]!);
            }
        }
    }

    [Fact]
    public void A_missing_field_keeps_the_records_default()
    {
        foreach (var options in new[] { RecordFormat.Options, Chained })
        {
            var task = JsonSerializer.Deserialize<TaskItem>("""{"id":"t"}""", options)!;
            Assert.Equal(4, task.Priority);
            Assert.Equal(TaskSources.App, task.Source);
            Assert.Equal("", task.Content);
            Assert.NotNull(task.Labels);
            Assert.NotNull(task.Comments);
            Assert.NotNull(task.Completions);
            var project = JsonSerializer.Deserialize<TaskProject>("""{"id":"p"}""", options)!;
            Assert.Equal(ProjectViews.List, project.View);
            Assert.Equal("#808080", project.Color);
            Assert.NotNull(project.Sections);
            var settings = JsonSerializer.Deserialize<ListSettings>("""{}""", options)!;
            Assert.Equal(ListSettings.SettingsId, settings.Id);
            Assert.NotNull(settings.Keywords);
            Assert.Equal("", JsonSerializer.Deserialize<TaskLabel>("""{"id":"l"}""", options)!.UpdatedBy);
        }
    }

    [Fact]
    public void Reading_is_case_insensitive_and_takes_seconds_of_a_time()
    {
        var task = JsonSerializer.Deserialize<TaskItem>("""{"ID":"t","Content":"x","dueTime":"07:30:00","priority":1}""", RecordFormat.Options)!;
        Assert.Equal("t", task.Id);
        Assert.Equal(new TimeOnly(7, 30), task.DueTime);
        Assert.Equal(1, task.Priority);
    }

    [Fact]
    public void The_merge_keeps_both_sides_through_the_generated_contracts()
    {
        var original = Task();
        var merged = TaskRules.Merge(original, original with { Priority = 1 }, original with { Description = "neu", Revision = 4 });
        Assert.Equal(1, merged.Priority);
        Assert.Equal("neu", merged.Description);
        Assert.Equal(4, merged.Revision);
        Assert.Equal(["priority"], TaskRules.ChangedFields(original, original with { Priority = 1 }));
    }

    [Fact]
    public void A_record_of_a_newer_format_is_newer()
    {
        Assert.True(RecordFormat.IsNewer(Task() with { FormatVersion = RecordFormat.FormatVersion + 1 }));
        Assert.False(RecordFormat.IsNewer(Task()));
    }
}
