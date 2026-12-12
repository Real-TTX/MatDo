namespace MatDo.Domain.Tests;

/// <summary>
/// The inputs of the shared fixtures (src/MatDo.Domain/Fixtures): the texts of the quick add and the rules of repetitions. The expected results in the
/// JSON are what this package answers; <c>MATDO_WRITE_FIXTURES=1 dotnet test --filter Fixture</c> writes them anew after a change of the domain (then
/// read the diff: every changed answer is a changed behaviour, and MatDo for iOS must follow).
/// </summary>
internal static class FixtureCases
{
    /// <summary>The texts read with the default context (<see cref="FixtureTests.DefaultContext"/>).</summary>
    public static readonly string[] Texts =
    [
        "Milch kaufen",
        "Milch kaufen heute",
        "Milch kaufen morgen",
        "Milch kaufen übermorgen",
        "Milch kaufen today",
        "Milch kaufen tomorrow",
        "Morgen Milch kaufen",
        "Milch kaufen in 3 Tagen",
        "Milch kaufen in drei Tagen",
        "Milch kaufen in 2 Wochen",
        "Milch kaufen in einer Woche",
        "Milch kaufen in 5 days",
        "Bericht am Freitag",
        "Bericht Freitag",
        "Bericht am Montag",
        "Bericht nächsten Montag",
        "Bericht next friday",
        "Bericht am 24.12.",
        "Bericht am 24.12.2027",
        "Bericht am 1.3.",
        "Bericht 2026-11-05",
        "Bericht am 24. Dezember",
        "Bericht 3. März",
        "Bericht on Dec 24",
        "Bericht December 24th",
        "Bericht nächste Woche",
        "Bericht am Wochenende",
        "Bericht Monatsende",
        "Bericht bis Freitag",
        "Bericht am 25.",
        "Anrufen morgen um 15 Uhr",
        "Anrufen morgen 15:30",
        "Anrufen morgen um 9.30 Uhr",
        "Anrufen morgen at 3pm",
        "Anrufen morgen 3:15 pm",
        "Anrufen morgen um 7 abends",
        "Anrufen morgen um halb 4",
        "Anrufen morgen um halb 5 nachmittags",
        "Anrufen morgen um drei Uhr nachmittags",
        "Anrufen morgen früh",
        "Anrufen morgen Abend",
        "Anrufen um 15 Uhr",
        "Anrufen um 8 Uhr",
        "3 Äpfel kaufen",
        "Angebot schreiben #eimer",
        "Rasen mähen #Haus und Garten morgen",
        "Projekt EIMER Angebot schreiben übermorgen 9:30",
        "Projekt Neubau planen",
        "Mama anrufen @telefon @neu p1 #Arbeit /Planung",
        "Mama anrufen Label wichtig Priorität 2 Projekt Arbeit Abschnitt In Arbeit",
        "Steuer Priorität hoch",
        "Mail an max@example.com schreiben",
        "Müll rausbringen jeden Montag",
        "Müll rausbringen jeden Dienstag",
        "Müll rausbringen täglich",
        "Müll rausbringen jeden Tag",
        "Müll rausbringen every day",
        "Müll rausbringen alle 2 Wochen",
        "Müll rausbringen werktags",
        "Müll rausbringen jeden Monat",
        "Müll rausbringen jeden 15.",
        "Müll rausbringen jeden Montag und Donnerstag",
        "Müll rausbringen jeden Mo, Mi und Fr",
        "Müll rausbringen montags und donnerstags",
        "Müll rausbringen every tuesday and thursday",
        "Müll rausbringen jede Woche am Di und Fr",
        "Müll rausbringen alle 2 Wochen am Montag",
        "Müll rausbringen every 2 weeks on friday",
        "Müll rausbringen every 3 days",
        "Müll rausbringen every 15th",
        "Müll rausbringen jeden zweiten Mittwoch",
        "Müll rausbringen every other friday",
        "Müll rausbringen jeden zweiten Tag",
        "Müll rausbringen jede zweite Woche am Donnerstag",
        "Müll rausbringen jeden dritten Monat",
        "Müll rausbringen every other week",
        "Müll rausbringen jeden letzten Freitag",
        "Müll rausbringen jeden ersten Montag im Monat",
        "Müll rausbringen every last friday of the month",
        "Müll rausbringen jeden Monatsletzten",
        "Müll rausbringen jeden Monat am 1.",
        "Müll rausbringen alle 3 Monate am letzten Tag",
        "Müll rausbringen alle 3 Monate ab Erledigung",
        "Müll rausbringen every! 3 months",
        "Müll rausbringen every 3 months after completion",
        "Müll rausbringen jeden Montag bis 31.12.",
        "Müll rausbringen täglich until friday",
        "Müll rausbringen jährlich am 24.12.",
        "Müll rausbringen alle 2 Wochen ab 2.11.",
        "Müll rausbringen jeden Freitag ab 1.12.",
        "Bericht schreiben bis Freitag",
        "Filter wechseln alle 3 Monate ab Erledigung bis 31.12.2027 um 9 Uhr",
        "Tabletten jeden Tag um 8 Uhr",
        "Steuererklärung morgen Deadline 31.12. Beschreibung Belege von 2025 sammeln",
        "Antrag {Freitag}",
        "Morgen um 17 Uhr Milch kaufen. Projekt EIMER.",
        "Morgen um 17 Uhr Milch kaufen. Projekt EIMER. Priorität 2.",
        "Termin am Montag verschieben auf Freitag",
        "Termin bei Dr.",
        "Rechnung schreiben.",
        "Wäsche waschen jeden Montag",
        "Bad putzen jeden 2. Samstag",
        "Miete zahlen jeden Monat am 1.",
        "Zeitung jeden Werktag um 7 Uhr",
        "Gießen alle 3 Tage ab Erledigung",
        "Report every friday at 9am",
        "Sport jeden Dienstag und Donnerstag bis 31.12.",
        "Steuer jedes Jahr am 31. Mai",
        "Plan letzter Freitag im Monat",
        "Termin übermorgen um 14:15 #Arbeit /In Arbeit @wichtig p3 {Freitag}",
        "Notiz Beschreibung mit Details",
        "🎉 Party morgen 20 Uhr",
        "Frist Montag Bericht",
        "Abschnitt Planung Konzept #Arbeit",
    ];

    /// <summary>Texts read with a context of their own: new projects allowed, another time of day, kinds switched off.</summary>
    public static readonly (string Text, bool AllowNewProjects, string? Now, string[] Disabled)[] Variants =
    [
        ("Projekt Neubau planen", true, null, []),
        ("Haus #Neubau morgen", true, null, []),
        ("Mama anrufen @telefon @neu p1 #Arbeit /Planung", true, null, []),
        ("Anrufen um 15 Uhr", false, "16:00", []),
        ("Anrufen um 8 Uhr", false, "07:00", []),
        ("Anrufen morgen früh", false, "23:30", []),
        ("Treffen heute Abend", false, "21:00", []),
        ("Buch Montag lesen um 9 Uhr", false, null, ["date", "time"]),
        ("Film 2012 schauen morgen", false, null, ["date"]),
        ("Tickets p1 kaufen #Arbeit", false, null, ["priority", "project"]),
    ];

    /// <summary>Rules of repetitions: their next date on a check-off (rule, due date, today).</summary>
    public static readonly (string Rule, string? Due, string Today)[] NextDue =
    [
        ("d:1", "2026-10-19", "2026-10-19"), ("d:3", "2026-10-19", "2026-10-19"), ("d:1", "2026-10-10", "2026-10-19"), ("wd", "2026-10-23", "2026-10-23"),
        ("w:1", "2026-10-19", "2026-10-19"), ("w:2", "2026-10-19", "2026-10-19"), ("w:1:1,4", "2026-10-19", "2026-10-19"), ("w:1:1,4", "2026-10-22", "2026-10-22"),
        ("w:2:1,3,5", "2026-10-23", "2026-10-23"), ("m:1", "2026-01-31", "2026-01-31"), ("m:1:15", "2026-10-15", "2026-10-15"), ("m:1:L", "2026-01-31", "2026-01-31"),
        ("m:1:L", "2026-02-28", "2026-02-28"), ("m:1:1x1", "2026-10-05", "2026-10-05"), ("m:1:Lx5", "2026-10-30", "2026-10-30"), ("m:2:31", "2026-10-31", "2026-10-31"),
        ("y:1", "2024-02-29", "2024-02-29"), ("y:2", "2026-05-31", "2026-05-31"), ("m:3;c", "2026-01-10", "2026-01-20"), ("m:3", "2026-01-10", "2026-01-20"),
        ("w:1:1;u=2026-10-26", "2026-10-19", "2026-10-19"), ("w:1:1;u=2026-10-25", "2026-10-19", "2026-10-19"), ("d:1", null, "2026-10-19"), ("d:2;c", null, "2026-10-19"),
        ("wd;c", "2026-10-16", "2026-10-24"), ("m:1:31", "2026-10-31", "2026-11-05"),
    ];

    /// <summary>Rules of repetitions: their first date on or after a start.</summary>
    public static readonly (string Rule, string Start)[] FirstOnOrAfter =
    [
        ("d:1", "2026-10-19"), ("wd", "2026-10-24"), ("w:1:5", "2026-10-19"), ("w:1:1,4", "2026-10-20"), ("w:2:3", "2026-10-22"), ("m:1:15", "2026-10-19"),
        ("m:1:15", "2026-10-15"), ("m:1:L", "2026-02-03"), ("m:1:1x1", "2026-10-06"), ("m:1:Lx5", "2026-10-31"), ("m:1:31", "2026-11-01"), ("y:1", "2026-10-19"),
        ("m:1:L;u=2026-10-01", "2026-10-19"),
    ];

    /// <summary>Rules that are valid or not; a valid one reads back to a text and is described in both languages.</summary>
    public static readonly string[] Rules =
    [
        "d:1", "d:0", "d:3", "wd", "w:1", "w:2:1,3,5", "w:1:0", "w:1:8", "m:1", "m:1:15", "m:1:32", "m:1:L", "m:1:1x1", "m:1:Lx5", "m:1:5x1", "m:1:L;c",
        "m:1:Lx5;u=2027-01-31", "m:3;c;u=2026-12-31", "d:1;z", "y:1", "y:1;c", "x:1", "", "w:1:1,4", "m:12:L;c;u=2030-01-01", "w:1:1", "m:2:4x3",
    ];

    /// <summary>The parts of a month a date can repeat on (the choices of the editor).</summary>
    public static readonly string[] MonthParts = ["2026-11-27", "2026-11-03", "2026-10-31", "2026-02-28", "2026-10-19"];
}
