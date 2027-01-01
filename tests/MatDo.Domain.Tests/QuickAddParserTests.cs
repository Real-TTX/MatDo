namespace MatDo.Domain.Tests;

public sealed class QuickAddParserTests
{
    // Monday, 19 October 2026, 10:00
    private static readonly DateOnly Today = new(2026, 10, 19);

    private static ParseContext Ctx(bool newProjects = false, TimeOnly? now = null) => new()
    {
        Today = Today,
        Now = now ?? new TimeOnly(10, 0),
        Projects = ["EIMER", "Haus und Garten", "Arbeit", "Eingang"],
        Labels = ["einkauf", "telefon", "wichtig"],
        Sections = new Dictionary<string, IReadOnlyList<string>> { ["arbeit"] = ["Planung", "In Arbeit"], [string.Empty] = [] },
        Keywords = new Dictionary<KeywordKind, IReadOnlyList<string>>
        {
            [KeywordKind.Project] = ["Projekt", "Project"],
            [KeywordKind.Label] = ["Label", "Etikett"],
            [KeywordKind.Priority] = ["Priorität", "Priority"],
            [KeywordKind.Section] = ["Abschnitt"],
            [KeywordKind.Deadline] = ["Deadline", "Frist"],
            [KeywordKind.Description] = ["Beschreibung", "Notiz"],
        },
        AllowNewProjects = newProjects,
    };

    private static ParseResult P(string text, ParseContext? ctx = null) => QuickAddParser.Parse(text, ctx ?? Ctx());

    [Fact]
    public void Plain_text_is_the_title()
    {
        var r = P("Milch kaufen");
        Assert.Equal("Milch kaufen", r.Title);
        Assert.Null(r.DueDate);
        Assert.Null(r.Project);
        Assert.Empty(r.Tokens);
    }

    [Theory]
    [InlineData("Milch kaufen heute", 0)]
    [InlineData("Milch kaufen morgen", 1)]
    [InlineData("Milch kaufen übermorgen", 2)]
    [InlineData("Milch kaufen today", 0)]
    [InlineData("Milch kaufen tomorrow", 1)]
    [InlineData("Morgen Milch kaufen", 1)]
    [InlineData("Milch kaufen in 3 Tagen", 3)]
    [InlineData("Milch kaufen in drei Tagen", 3)]
    [InlineData("Milch kaufen in 2 Wochen", 14)]
    [InlineData("Milch kaufen in einer Woche", 7)]
    [InlineData("Milch kaufen in 5 days", 5)]
    public void Relative_dates(string text, int days)
    {
        var r = P(text);
        Assert.Equal(Today.AddDays(days), r.DueDate);
        Assert.Equal("Milch kaufen", r.Title);
    }

    [Theory]
    [InlineData("Bericht am Freitag", 2026, 10, 23)]
    [InlineData("Bericht Freitag", 2026, 10, 23)]
    [InlineData("Bericht am Montag", 2026, 10, 19)]
    [InlineData("Bericht nächsten Montag", 2026, 10, 26)]
    [InlineData("Bericht next friday", 2026, 10, 23)]
    [InlineData("Bericht am 24.12.", 2026, 12, 24)]
    [InlineData("Bericht am 24.12.2027", 2027, 12, 24)]
    [InlineData("Bericht am 1.3.", 2027, 3, 1)]
    [InlineData("Bericht 2026-11-05", 2026, 11, 5)]
    [InlineData("Bericht am 24. Dezember", 2026, 12, 24)]
    [InlineData("Bericht 3. März", 2027, 3, 3)]
    [InlineData("Bericht on Dec 24", 2026, 12, 24)]
    [InlineData("Bericht December 24th", 2026, 12, 24)]
    [InlineData("Bericht nächste Woche", 2026, 10, 26)]
    [InlineData("Bericht am Wochenende", 2026, 10, 24)]
    [InlineData("Bericht Monatsende", 2026, 10, 31)]
    [InlineData("Bericht bis Freitag", 2026, 10, 23)]
    [InlineData("Bericht am 25.", 2026, 10, 25)]
    public void Absolute_dates(string text, int y, int m, int d)
    {
        var r = P(text);
        Assert.Equal(new DateOnly(y, m, d), r.DueDate);
        Assert.Equal("Bericht", r.Title);
    }

    [Theory]
    [InlineData("Anrufen morgen um 15 Uhr", 15, 0)]
    [InlineData("Anrufen morgen 15:30", 15, 30)]
    [InlineData("Anrufen morgen um 9.30 Uhr", 9, 30)]
    [InlineData("Anrufen morgen at 3pm", 15, 0)]
    [InlineData("Anrufen morgen 3:15 pm", 15, 15)]
    [InlineData("Anrufen morgen um 7 abends", 19, 0)]
    [InlineData("Anrufen morgen um halb 4", 3, 30)]
    [InlineData("Anrufen morgen um halb 5 nachmittags", 16, 30)]
    [InlineData("Anrufen morgen um drei Uhr nachmittags", 15, 0)]
    [InlineData("Anrufen morgen früh", 8, 0)]
    [InlineData("Anrufen morgen Abend", 19, 0)]
    public void Times(string text, int h, int min)
    {
        var r = P(text);
        Assert.Equal(Today.AddDays(1), r.DueDate);
        Assert.Equal(new TimeOnly(h, min), r.DueTime);
        Assert.Equal("Anrufen", r.Title);
    }

    [Fact]
    public void A_time_alone_is_today_or_tomorrow_when_it_has_passed()
    {
        Assert.Equal(Today, P("Anrufen um 15 Uhr").DueDate);
        Assert.Equal(Today.AddDays(1), P("Anrufen um 8 Uhr").DueDate);
    }

    [Fact]
    public void A_bare_number_is_no_time()
    {
        var r = P("3 Äpfel kaufen");
        Assert.Null(r.DueTime);
        Assert.Equal("3 Äpfel kaufen", r.Title);
    }

    [Fact]
    public void Project_by_hash_and_by_keyword()
    {
        Assert.Equal("EIMER", P("Angebot schreiben #eimer").Project);
        Assert.Equal("Haus und Garten", P("Rasen mähen #Haus und Garten morgen").Project);

        var r = P("Projekt EIMER Angebot schreiben übermorgen 9:30");
        Assert.Equal("EIMER", r.Project);
        Assert.Equal("Angebot schreiben", r.Title);
        Assert.Equal(Today.AddDays(2), r.DueDate);
        Assert.Equal(new TimeOnly(9, 30), r.DueTime);
    }

    [Fact]
    public void An_unknown_project_stays_in_the_title_unless_new_ones_are_allowed()
    {
        var r = P("Projekt Neubau planen");
        Assert.Null(r.Project);
        Assert.Equal("Projekt Neubau planen", r.Title);

        var n = P("Projekt Neubau planen", Ctx(newProjects: true));
        Assert.Equal("Neubau", n.Project);
        Assert.True(n.ProjectIsNew);
        Assert.Equal("planen", n.Title);
    }

    [Fact]
    public void Labels_priority_and_section()
    {
        var r = P("Mama anrufen @telefon @neu p1 #Arbeit /Planung");
        Assert.Equal(["telefon", "neu"], r.Labels);
        Assert.Equal(1, r.Priority);
        Assert.Equal("Arbeit", r.Project);
        Assert.Equal("Planung", r.Section);
        Assert.Equal("Mama anrufen", r.Title);

        var k = P("Mama anrufen Label wichtig Priorität 2 Projekt Arbeit Abschnitt In Arbeit");
        Assert.Equal(["wichtig"], k.Labels);
        Assert.Equal(2, k.Priority);
        Assert.Equal("In Arbeit", k.Section);
        Assert.Equal("Mama anrufen", k.Title);

        Assert.Equal(1, P("Steuer Priorität hoch").Priority);
    }

    [Fact]
    public void An_address_is_no_label()
    {
        var r = P("Mail an max@example.com schreiben");
        Assert.Empty(r.Labels);
        Assert.Equal("Mail an max@example.com schreiben", r.Title);
    }

    [Theory]
    [InlineData("Müll rausbringen jeden Montag", "w:1:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden Dienstag", "w:1:2", 2026, 10, 20)]
    [InlineData("Müll rausbringen täglich", "d:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden Tag", "d:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen every day", "d:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen alle 2 Wochen", "w:2", 2026, 10, 19)]
    [InlineData("Müll rausbringen werktags", "wd", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden Monat", "m:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden 15.", "m:1:15", 2026, 11, 15)]
    [InlineData("Müll rausbringen jeden Montag und Donnerstag", "w:1:1,4", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden Mo, Mi und Fr", "w:1:1,3,5", 2026, 10, 19)]
    [InlineData("Müll rausbringen montags und donnerstags", "w:1:1,4", 2026, 10, 19)]
    [InlineData("Müll rausbringen every tuesday and thursday", "w:1:2,4", 2026, 10, 20)]
    [InlineData("Müll rausbringen jede Woche am Di und Fr", "w:1:2,5", 2026, 10, 20)]
    [InlineData("Müll rausbringen alle 2 Wochen am Montag", "w:2:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen every 2 weeks on friday", "w:2:5", 2026, 10, 23)]
    [InlineData("Müll rausbringen every 3 days", "d:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen every 15th", "m:1:15", 2026, 11, 15)]
    [InlineData("Müll rausbringen jeden zweiten Mittwoch", "w:2:3", 2026, 10, 21)]
    [InlineData("Müll rausbringen every other friday", "w:2:5", 2026, 10, 23)]
    [InlineData("Müll rausbringen jeden zweiten Tag", "d:2", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede zweite Woche am Donnerstag", "w:2:4", 2026, 10, 22)]
    [InlineData("Müll rausbringen jeden dritten Monat", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen every other week", "w:2", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden letzten Freitag", "m:1:Lx5", 2026, 10, 30)]
    [InlineData("Müll rausbringen jeden ersten Montag im Monat", "m:1:1x1", 2026, 11, 2)]
    [InlineData("Müll rausbringen every last friday of the month", "m:1:Lx5", 2026, 10, 30)]
    [InlineData("Müll rausbringen jeden Monatsletzten", "m:1:L", 2026, 10, 31)]
    [InlineData("Müll rausbringen jeden Monat am 1.", "m:1:1", 2026, 11, 1)]
    [InlineData("Müll rausbringen alle 3 Monate am letzten Tag", "m:3:L", 2026, 10, 31)]
    [InlineData("Müll rausbringen alle 3 Monate ab Erledigung", "m:3;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen every! 3 months", "m:3;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen every 3 months after completion", "m:3;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden Montag bis 31.12.", "w:1:1;u=2026-12-31", 2026, 10, 19)]
    [InlineData("Müll rausbringen täglich until friday", "d:1;u=2026-10-23", 2026, 10, 19)]
    [InlineData("Müll rausbringen jährlich am 24.12.", "y:1", 2026, 12, 24)]
    [InlineData("Müll rausbringen alle 2 Wochen ab 2.11.", "w:2", 2026, 11, 2)]
    [InlineData("Müll rausbringen jeden Freitag ab 1.12.", "w:1:5", 2026, 12, 4)]
    [InlineData("Müll rausbringen every 1st monday", "m:1:1x1", 2026, 11, 2)]
    [InlineData("Müll rausbringen every 3rd friday", "m:1:3x5", 2026, 11, 20)]
    [InlineData("Müll rausbringen every 2nd monday", "m:1:2x1", 2026, 11, 9)]
    [InlineData("Müll rausbringen every 4th tuesday of the month", "m:1:4x2", 2026, 10, 27)]
    [InlineData("Müll rausbringen every 3rd fri", "m:1:3x5", 2026, 11, 20)]
    [InlineData("Müll rausbringen every last sat", "m:1:Lx6", 2026, 10, 31)]
    [InlineData("Müll rausbringen every! 1st monday", "m:1:1x1;c", 2026, 11, 2)]
    [InlineData("Müll rausbringen jeden 1. Montag", "m:1:1x1", 2026, 11, 2)]
    [InlineData("Müll rausbringen jeden 3. Freitag", "m:1:3x5", 2026, 11, 20)]
    [InlineData("Müll rausbringen jeden 3. Fr", "m:1:3x5", 2026, 11, 20)]
    [InlineData("Müll rausbringen jeden 1. Do", "m:1:1x4", 2026, 11, 5)]
    [InlineData("Müll rausbringen jeden 1. so im monat", "m:1:1x7", 2026, 11, 1)]
    [InlineData("Müll rausbringen jeden 2. Montag", "w:2:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden 2. Montag im Monat", "m:1:2x1", 2026, 11, 9)]
    [InlineData("Müll rausbringen jeden Monat am 1. Montag", "m:1:1x1", 2026, 11, 2)]
    [InlineData("Müll rausbringen every month on the 3rd friday", "m:1:3x5", 2026, 11, 20)]
    [InlineData("Müll rausbringen alle 2 Monate am 2. Dienstag", "m:2:2x2", 2026, 11, 10)]
    [InlineData("Müll rausbringen every 15th day of the month", "m:1:15", 2026, 11, 15)]
    [InlineData("Müll rausbringen every 2nd day", "d:2", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden 2. Tag", "d:2", 2026, 10, 19)]
    [InlineData("Müll rausbringen every 10th day", "d:10", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede 2. Woche am Donnerstag", "w:2:4", 2026, 10, 22)]
    [InlineData("Müll rausbringen every 3rd month", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen every jan 27", "y:1", 2027, 1, 27)]
    [InlineData("Müll rausbringen every 27 january", "y:1", 2027, 1, 27)]
    [InlineData("Müll rausbringen every 27th of january", "y:1", 2027, 1, 27)]
    [InlineData("Müll rausbringen every october 19th", "y:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden 27. Januar", "y:1", 2027, 1, 27)]
    [InlineData("Müll rausbringen jeden 24.12.", "y:1", 2026, 12, 24)]
    [InlineData("Müll rausbringen jeden 29. Februar", "y:1", 2028, 2, 29)]
    [InlineData("Müll rausbringen jeden 27. Januar ab 1.3.2027", "y:1", 2028, 1, 27)]
    [InlineData("Müll rausbringen every last day", "m:1:L", 2026, 10, 31)]
    [InlineData("Müll rausbringen jeden letzten Tag", "m:1:L", 2026, 10, 31)]
    [InlineData("Müll rausbringen every quarter", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen jedes Quartal am 1.", "m:3:1", 2026, 11, 1)]
    [InlineData("Müll rausbringen every weekend", "w:1:6", 2026, 10, 24)]
    [InlineData("Müll rausbringen jedes Wochenende", "w:1:6", 2026, 10, 24)]
    [InlineData("Müll rausbringen every other weekend", "w:2:6", 2026, 10, 24)]
    [InlineData("Müll rausbringen jedes zweite Wochenende", "w:2:6", 2026, 10, 24)]
    [InlineData("Müll rausbringen every! day", "d:1;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen every! month", "m:1;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen every! weekday", "wd;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede! Woche", "w:1;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede 3 Monate", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen jedes 3 Monate", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden 3 Monate", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede! 3 Monate", "m:3;c", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede 2 Wochen am Montag", "w:2:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jeden 10 Tage", "d:10", 2026, 10, 19)]
    [InlineData("Müll rausbringen jedes Quartal", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen jedes Vierteljahr", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen vierteljährlich", "m:3", 2026, 10, 19)]
    [InlineData("Müll rausbringen jedes Monat", "m:1", 2026, 10, 19)]
    [InlineData("Müll rausbringen jede 3 Monate am 20.", "m:3:20", 2026, 10, 20)]
    public void Recurrence(string text, string rule, int y, int m, int d)
    {
        var r = P(text);
        Assert.Equal(rule, r.Recurrence);
        Assert.Equal(new DateOnly(y, m, d), r.DueDate);
        Assert.Equal("Müll rausbringen", r.Title);
    }

    [Theory]
    [InlineData("Report every 5th friday")] // there is no rule for a fifth weekday
    [InlineData("Party every last day of school")]
    [InlineData("Trinken every quarter of an hour")]
    [InlineData("Bericht every 31 february")]
    public void No_repeat_instead_of_a_wrong_one(string text) => Assert.Null(P(text).Recurrence);

    [Theory]
    [InlineData("every 1st do the dishes", "m:1:1", "do the dishes")]
    [InlineData("jeden 3. Fr. Müller anrufen", "m:1:3", "Fr. Müller anrufen")]
    public void A_day_of_the_month_before_a_word_that_is_no_weekday(string text, string rule, string title)
    {
        var r = P(text);
        Assert.Equal(rule, r.Recurrence);
        Assert.Equal(title, r.Title);
    }

    [Fact]
    public void The_day_before_new_year()
    {
        var ctx = new ParseContext { Today = new DateOnly(2026, 12, 30), Now = new TimeOnly(10, 0) };
        var r = QuickAddParser.Parse("Team every 1st monday", ctx);
        Assert.Equal(("m:1:1x1", new DateOnly(2027, 1, 4), "Team"), (r.Recurrence, r.DueDate, r.Title));
        r = QuickAddParser.Parse("Team every 3rd friday", ctx);
        Assert.Equal(("m:1:3x5", new DateOnly(2027, 1, 15), "Team"), (r.Recurrence, r.DueDate, r.Title));
        r = QuickAddParser.Parse("Team every 2nd monday", ctx);
        Assert.Equal(("m:1:2x1", new DateOnly(2027, 1, 11), "Team"), (r.Recurrence, r.DueDate, r.Title));
    }

    [Fact]
    public void Until_without_a_repeat_is_the_due_date()
    {
        var r = P("Bericht schreiben bis Freitag");
        Assert.Null(r.Recurrence);
        Assert.Equal(new DateOnly(2026, 10, 23), r.DueDate);
        Assert.Equal("Bericht schreiben", r.Title);
    }

    [Fact]
    public void A_repeat_with_its_options_is_one_highlight_kind()
    {
        var r = P("Filter wechseln alle 3 Monate ab Erledigung bis 31.12.2027 um 9 Uhr");
        Assert.Equal("m:3;c;u=2027-12-31", r.Recurrence);
        Assert.Equal(new TimeOnly(9, 0), r.DueTime);
        Assert.Equal("Filter wechseln", r.Title);
        Assert.Equal(3, r.Tokens.Count(t => t.Kind == TokenKind.Recurrence));
    }

    [Fact]
    public void Recurrence_with_a_time_that_has_passed_starts_tomorrow()
    {
        var r = P("Tabletten jeden Tag um 8 Uhr");
        Assert.Equal("d:1", r.Recurrence);
        Assert.Equal(new TimeOnly(8, 0), r.DueTime);
        Assert.Equal(Today.AddDays(1), r.DueDate);
    }

    [Fact]
    public void Deadline_and_description()
    {
        var r = P("Steuererklärung morgen Deadline 31.12. Beschreibung Belege von 2025 sammeln");
        Assert.Equal(Today.AddDays(1), r.DueDate);
        Assert.Equal(new DateOnly(2026, 12, 31), r.Deadline);
        Assert.Equal("Belege von 2025 sammeln", r.Description);
        Assert.Equal("Steuererklärung", r.Title);

        Assert.Equal(new DateOnly(2026, 10, 23), P("Antrag {Freitag}").Deadline);
    }

    [Fact]
    public void Dictation_with_punctuation()
    {
        var r = P("Morgen um 17 Uhr Milch kaufen. Projekt EIMER.");
        Assert.Equal("Milch kaufen", r.Title);
        Assert.Equal("EIMER", r.Project);
        Assert.Equal(Today.AddDays(1), r.DueDate);
        Assert.Equal(new TimeOnly(17, 0), r.DueTime);
    }

    [Fact]
    public void Dictation_with_several_sentences()
    {
        var r = P("Morgen um 17 Uhr Milch kaufen. Projekt EIMER. Priorität 2.");
        Assert.Equal("Milch kaufen", r.Title);
        Assert.Equal(2, r.Priority);
        Assert.Equal("EIMER", r.Project);
    }

    [Fact]
    public void Only_the_first_date_counts()
    {
        var r = P("Termin am Montag verschieben auf Freitag");
        Assert.Equal(Today, r.DueDate);
        Assert.Equal("Termin verschieben auf Freitag", r.Title);
    }

    [Fact]
    public void A_kind_that_is_switched_off_is_not_read()
    {
        var ctx = new ParseContext
        {
            Today = Today,
            Now = new TimeOnly(10, 0),
            Disabled = new HashSet<TokenKind> { TokenKind.Date, TokenKind.Time },
        };
        var r = QuickAddParser.Parse("Buch Morgen lesen", ctx);
        Assert.Null(r.DueDate);
        Assert.Equal("Buch Morgen lesen", r.Title);
    }

    [Fact]
    public void Tokens_point_at_the_text()
    {
        const string text = "Milch kaufen morgen #EIMER p2";
        var r = P(text);
        Assert.Contains(r.Tokens, t => t.Kind == TokenKind.Date && text.Substring(t.Start, t.Length) == "morgen");
        Assert.Contains(r.Tokens, t => t.Kind == TokenKind.Project && text.Substring(t.Start, t.Length) == "#EIMER");
        Assert.Contains(r.Tokens, t => t.Kind == TokenKind.Priority && text.Substring(t.Start, t.Length) == "p2");
    }

    [Fact]
    public void Abbreviation_keeps_its_full_stop()
    {
        Assert.Equal("Termin bei Dr.", P("Termin bei Dr.").Title);
        Assert.Equal("Rechnung schreiben", P("Rechnung schreiben.").Title);
    }
}
