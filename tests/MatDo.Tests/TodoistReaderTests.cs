using System.IO.Compression;
using System.Text;
using MatDo.Services.Import;

namespace MatDo.Tests;

/// <summary>The files of Todoist (Services/Import/TodoistReader): the CSV of a project, a backup, the words of its dates, and files that are none or hurt.</summary>
public sealed class TodoistReaderTests
{
    // a Wednesday
    private static readonly DateOnly Today = new(2026, 12, 30);

    private static readonly TimeOnly Now = new(10, 0);

    public const string Header = "TYPE,CONTENT,DESCRIPTION,PRIORITY,INDENT,AUTHOR,RESPONSIBLE,DATE,DATE_LANG,TIMEZONE,DURATION,DURATION_UNIT,DEADLINE,DEADLINE_LANG,IS_COLLAPSED\n";

    public const string Haus = Header
        + "meta,view_style=board,,,,,,,,,,,,,\n"
        + "note,Alles rund ums Haus,,,,Anna (1),,,,,,,,,\n"
        + "task,Müll rausbringen @haushalt @Draußen,\"Tonne, blau\n\"\"Papier\"\"\",1,1,Anna (1),,every monday at 19:00,en,Europe/Berlin,15,minute,,,\n"
        + "note,\"Siehe [[file {\"\"file_name\"\":\"\"plan.pdf\"\",\"\"file_url\"\":\"\"https://files.example.com/plan.pdf\"\",\"\"file_type\"\":\"\"application/pdf\"\"}]]\",,,,Anna (1),,,,,,,,,\n"
        + "note,Danke!,,,,Ben (2),,,,,,,,,\n"
        + ",,,,,,,,,,,,,,\n"
        + "section,Garten,,,,,,,,,,,,,FALSE\n"
        + "task,Beet,,4,1,Anna (1),Ben (2),2027-03-01,en,Europe/Berlin,,None,2027-03-15,en,\n"
        + "task,Erde kaufen,,2,2,Anna (1),,,en,Europe/Berlin,,None,,,\n"
        + "task,Säcke zählen,,3,3,Anna (1),,,en,Europe/Berlin,,None,,,\n"
        + "task,Samen,,4,2,Anna (1),,,en,Europe/Berlin,,None,,,\n"
        + "task,Versicherung,,4,1,Anna (1),,every year,en,Europe/Berlin,,None,,,\n";

    public static byte[] Zip(params (string Name, string Text)[] files)
    {
        using var all = new MemoryStream();
        using (var zip = new ZipArchive(all, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        return all.ToArray();
    }

    private static Task<TodoistFile> ReadAsync(string name, byte[] bytes) => TodoistReader.ReadAsync(name, new MemoryStream(bytes), Today, Now);

    private static Task<TodoistFile> ReadAsync(string name, string text) => ReadAsync(name, Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task A_project_with_sections_sub_tasks_labels_comments_and_dates()
    {
        var file = await ReadAsync("Haus [2203306141].csv", Haus);
        Assert.Null(file.Problem);
        var p = Assert.Single(file.Projects);
        Assert.Equal(("Haus", false, "board", 1), (p.Name, p.IsInbox, p.View, p.Files));
        Assert.Equal(["Garten"], p.Sections);
        Assert.Equal([new TodoistComment("Anna", "Alles rund ums Haus")], p.Comments);
        Assert.Equal(6, p.Tasks.Count);

        var bin = p.Tasks[0];
        Assert.Equal(("Müll rausbringen", "Tonne, blau\n\"Papier\"", 1, 15), (bin.Content, bin.Description, bin.Priority, bin.DurationMinutes!.Value));
        Assert.Equal(["haushalt", "Draußen"], bin.Labels);
        Assert.Null(bin.Section);
        Assert.Equal(new TodoistDate(new DateOnly(2027, 1, 4), new TimeOnly(19, 0), "w:1:1", "every monday at 19:00", false), bin.Date);
        Assert.Equal([new TodoistComment("Anna", "Siehe plan.pdf: https://files.example.com/plan.pdf"), new TodoistComment("Ben", "Danke!")], bin.Comments);

        var bed = p.Tasks[1];
        Assert.Equal(("Garten", new DateOnly(2027, 3, 1), new DateOnly(2027, 3, 15), true), (bed.Section, bed.Date!.Due, bed.Deadline!.Value, bed.IsAssigned));
        Assert.Same(bed, p.Tasks[2].Parent);
        Assert.Same(p.Tasks[2], p.Tasks[3].Parent);
        Assert.Same(bed, p.Tasks[4].Parent);
        Assert.Null(p.Tasks[5].Parent);
        Assert.True(p.Tasks[5].Date!.StartGuessed);
    }

    [Theory]
    [InlineData("2026-12-31", "2026-12-31", null, null, false)]
    [InlineData("2026-12-31 14:30", "2026-12-31", "14:30", null, false)]
    [InlineData("2026-12-31T14:30:00Z", "2026-12-31", "14:30", null, false)]
    [InlineData("31 Dec 2026", "2026-12-31", null, null, false)]
    [InlineData("Dec 31 2026", "2026-12-31", null, null, false)]
    [InlineData("31. Dez. 2026", "2026-12-31", null, null, false)]
    [InlineData("31 Dec 2026 14:30", "2026-12-31", "14:30", null, false)]
    [InlineData("tomorrow", "2026-12-31", null, null, false)]
    [InlineData("every day", "2026-12-30", null, "d:1", false)]
    [InlineData("every day at 9am", "2026-12-31", "09:00", "d:1", false)]
    [InlineData("every weekday", "2026-12-30", null, "wd", false)]
    [InlineData("every mon, thu", "2026-12-31", null, "w:1:1,4", false)]
    [InlineData("every 15th", "2027-01-15", null, "m:1:15", false)]
    [InlineData("every last day", "2026-12-31", null, "m:1:L", false)]
    [InlineData("every! 3 days", "2026-12-30", null, "d:3;c", true)]
    [InlineData("every 2 weeks", "2026-12-30", null, "w:2", true)]
    [InlineData("every month", "2026-12-30", null, "m:1", true)]
    [InlineData("every year", "2026-12-30", null, "y:1", true)]
    [InlineData("jeden Tag um 8:00", "2026-12-31", "08:00", "d:1", false)]
    [InlineData("jeden Freitag", "2027-01-01", null, "w:1:5", false)]
    [InlineData("2027-01-10 every month", "2027-01-10", null, "m:1", false)]
    [InlineData("every 1st monday", "2027-01-04", null, "m:1:1x1", false)]
    [InlineData("every 3rd friday at 10:30", "2027-01-15", "10:30", "m:1:3x5", false)]
    [InlineData("jeden 2. Montag", "2027-01-04", null, "w:2:1", true)] // every other week, as in the quick add
    [InlineData("jeden 2. Montag im Monat", "2027-01-11", null, "m:1:2x1", false)]
    [InlineData("every 2nd monday", "2027-01-11", null, "m:1:2x1", false)]
    [InlineData("every 3rd fri", "2027-01-15", null, "m:1:3x5", false)]
    [InlineData("jeden 24.12.", "2027-12-24", null, "y:1", false)]
    [InlineData("jeden 24.12. um 8:00", "2027-12-24", "08:00", "y:1", false)]
    [InlineData("every 27th of january", "2027-01-27", null, "y:1", false)]
    [InlineData("2027-02-01 jeden 24.12.", "2027-12-24", null, "y:1", false)]
    [InlineData("every last friday", "2027-01-29", null, "m:1:Lx5", false)]
    [InlineData("every other monday", "2027-01-04", null, "w:2:1", true)]
    [InlineData("every jan 27", "2027-01-27", null, "y:1", false)]
    [InlineData("every 27 january at 9:00", "2027-01-27", "09:00", "y:1", false)]
    [InlineData("jeden 27. Januar", "2027-01-27", null, "y:1", false)]
    [InlineData("jeden 3. Maerz", "2027-03-03", null, "y:1", false)]
    [InlineData("every feb 29", "2028-02-29", null, "y:1", false)]
    [InlineData("every may 5th", "2027-05-05", null, "y:1", false)]
    [InlineData("every 2nd day", "2026-12-30", null, "d:2", true)]
    [InlineData("jeden 3. Monat", "2026-12-30", null, "m:3", true)]
    [InlineData("every quarter", "2026-12-30", null, "m:3", true)]
    [InlineData("jede 3 Monate", "2026-12-30", null, "m:3", true)]
    [InlineData("jedes 3 Monate", "2026-12-30", null, "m:3", true)]
    [InlineData("jeden dritten Monat", "2026-12-30", null, "m:3", true)]
    [InlineData("jedes Quartal", "2026-12-30", null, "m:3", true)]
    [InlineData("jede! 3 Monate", "2026-12-30", null, "m:3;c", true)]
    [InlineData("every weekend", "2027-01-02", null, "w:1:6", false)]
    [InlineData("every morning", "2026-12-31", "09:00", "d:1", false)]
    [InlineData("jeden Abend", "2026-12-30", "19:00", "d:1", false)]
    [InlineData("jeden letzten Tag", "2026-12-31", null, "m:1:L", false)]
    [InlineData("every! day", "2026-12-30", null, "d:1;c", false)]
    [InlineData("every! month", "2026-12-30", null, "m:1;c", true)]
    [InlineData("jeden! Tag", "2026-12-30", null, "d:1;c", false)]
    [InlineData("every! monday", "2027-01-04", null, "w:1:1;c", false)]
    [InlineData("after 3 days", "2026-12-30", null, "d:3;c", true)]
    [InlineData("ev day", "2026-12-30", null, "d:1", false)]
    [InlineData("every day until 2027-02-01", "2026-12-30", null, "d:1;u=2027-02-01", false)]
    [InlineData("every 2 weeks starting 2027-02-01", "2027-02-01", null, "w:2", false)]
    [InlineData("every quarter starting 2027-02-01", "2027-02-01", null, "m:3", false)]
    [InlineData("every jan 27 until 2030-01-01", "2027-01-27", null, "y:1;u=2030-01-01", false)]
    [InlineData("every year at 8:00", "2026-12-30", "08:00", "y:1", true)]
    [InlineData("every! quarter at 8:00 until 2028-01-01", "2026-12-30", "08:00", "m:3;c;u=2028-01-01", true)]
    public void The_words_of_a_date(string words, string due, string? time, string? rule, bool guessed)
    {
        var date = TodoistReader.ReadDate(words, "en", Today, Now);
        Assert.NotNull(date);
        Assert.Equal((DateOnly.Parse(due), time is null ? null : TimeOnly.Parse(time), rule, guessed), (date.Due, date.Time, date.Rule, date.StartGuessed));
    }

    [Theory]
    [InlineData("15 janvier 2027", "fr", "2027-01-15")]
    [InlineData("tous les lundis", "fr", null)]
    [InlineData("every full moon", "en", null)]
    [InlineData("every monday except holidays", "en", null)]
    [InlineData("every 12 hours", "en", null)]
    [InlineData("every 1, 15", "en", null)]
    [InlineData("every 14 jan, 14 apr", "en", null)]
    [InlineData("every 5th friday", "en", null)]
    [InlineData("every feb 30", "en", null)]
    [InlineData("jeden 24.13.", "de", null)]
    [InlineData("every monday friday 2027-02-01", "en", null)]
    [InlineData("2026-13-45", "en", null)]
    [InlineData("2027-01-10 now and then", "en", null)]
    [InlineData("somewhen", "xx", null)]
    public void Another_language_only_as_a_plain_date_and_no_half_rules(string words, string language, string? due)
        => Assert.Equal(due is null ? null : DateOnly.Parse(due), TodoistReader.ReadDate(words, language, Today, Now)?.Due);

    [Fact]
    public async Task A_backup_has_a_project_per_file_and_names_what_it_leaves_out()
    {
        var file = await ReadAsync("backup.zip", Zip(
            ("Haus [22].csv", Haus), ("Inbox [11].csv", Header + "task,Milch,,4,1,,,,,,,,,,\n"), ("Leer [33].csv", string.Empty), ("Fremd.csv", "a,b\n1,2\n"),
            ("__MACOSX/._Haus [22].csv", "x"), ("readme.txt", "x")));
        Assert.Null(file.Problem);
        Assert.Equal([("Haus", false), ("Inbox", true)], file.Projects.Select(p => (p.Name, p.IsInbox)));
        Assert.Equal([new TodoistSkipped("Fremd", TodoistProblem.NotTodoist), new TodoistSkipped("Leer", TodoistProblem.Empty)], file.Skipped);
    }

    [Fact]
    public async Task What_is_no_export_says_why()
    {
        Assert.Equal(TodoistProblem.Empty, (await ReadAsync("a.csv", string.Empty)).Problem);
        Assert.Equal(TodoistProblem.NotTodoist, (await ReadAsync("a.csv", "Name,Datum\nx,y\n")).Problem);
        Assert.Equal(TodoistProblem.BadZip, (await ReadAsync("a.zip", "PK nothing")).Problem);
        Assert.Equal(TodoistProblem.NoCsv, (await ReadAsync("a.zip", Zip(("x.txt", "x")))).Problem);
        Assert.Equal(TodoistProblem.NotTodoist, (await ReadAsync("a.zip", Zip(("x.csv", "x")))).Problem);
        Assert.Equal(TodoistProblem.TooLarge, (await ReadAsync("a.csv", new byte[TodoistReader.MaxUpload + 1])).Problem);
    }

    [Fact]
    public async Task A_file_that_unpacks_to_very_much_is_left_out()
    {
        var file = await ReadAsync("bomb.zip", Zip(("Bombe.csv", new string('x', 12 * 1024 * 1024)), ("Gut.csv", Header + "task,Ja,,4,1,,,,,,,,,,\n")));
        Assert.Equal(["Gut"], file.Projects.Select(p => p.Name));
        Assert.Equal([new TodoistSkipped("Bombe", TodoistProblem.TooLarge)], file.Skipped);
    }

    [Fact]
    public async Task Tasks_beyond_the_limit_are_counted_and_their_comments_stay_with_nobody()
    {
        var rows = string.Concat(Enumerable.Range(0, TodoistReader.MaxTasks + 2).Select(i => $"task,T{i},,4,1,,,,,,,,,,\nnote,N{i},,,,,,,,,,,,,\n"));
        var p = Assert.Single((await ReadAsync("Viel.csv", Header + rows)).Projects);
        Assert.Equal((TodoistReader.MaxTasks, 2), (p.Tasks.Count, p.TooMany));
        Assert.Single(p.Tasks[^1].Comments);
        Assert.Empty(p.Comments);
    }

    [Fact]
    public async Task A_file_saved_by_a_german_Excel_and_an_old_one_with_fewer_columns()
    {
        var p = Assert.Single((await ReadAsync("Alt.csv", "\uFEFFTYPE;CONTENT;PRIORITY;INDENT\r\ntask;Anruf bei a@b.de um @30min;;\r\ntask;@nur;2;1\r\n")).Projects);
        Assert.Equal([("Anruf bei a@b.de um @30min", 4), ("@nur", 2)], p.Tasks.Select(t => (t.Content, t.Priority)));
        Assert.Equal(["nur"], p.Tasks[1].Labels);
    }
}
