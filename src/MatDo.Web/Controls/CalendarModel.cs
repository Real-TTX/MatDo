using MatDo.Domain.Calendar;
using MatDo.Services;

namespace MatDo.Controls;

/// <summary>The calendar of a project or of all tasks (<c>_TaskCalendar</c>): the period shown, its days with their tasks, the tasks without a date, and the addresses of the pages around it.</summary>
public sealed class CalendarModel
{
    /// <summary>The month or week of the calendar this browser saw last (the period is the address's, the kind of period is remembered).</summary>
    public const string Cookie = "md-cal";

    /// <summary>The editor of a day of the calendar (<see cref="DayEditor"/>).</summary>
    public const string DayEditorId = "qa-day";

    public required DateOnly Today { get; init; }

    public required string ReturnUrl { get; init; }

    /// <summary>The tasks are of several projects: each names its own.</summary>
    public bool ShowProject { get; init; }

    public required string Mode { get; init; }

    public required DateOnly Anchor { get; init; }

    public required string Title { get; init; }

    public required int Week { get; init; }

    public required IReadOnlyList<CalendarDay> Days { get; init; }

    public required IReadOnlyList<TaskRow> Undated { get; init; }

    /// <summary>The day whose tasks a phone lists under the month (the chosen one, else today in that month, else the first).</summary>
    public required DateOnly Selected { get; init; }

    public required Func<string?, DateOnly?, string> Url { get; init; }

    /// <summary>The address that adds a task on a day without the script: the day chosen and its editor open (<c>qa=qa-day</c>, again after each task).</summary>
    public required Func<DateOnly, string> AddUrl { get; init; }

    /// <summary>The editor of a new task on the chosen day (only while <c>qa=qa-day</c> asks for it: the page without the script, or after a task added there).</summary>
    public QuickAddModel? DayEditor { get; init; }

    /// <summary>The calendar a request asks for (<c>cal</c> month or week, <c>date</c> in the period, <c>day</c> the chosen one, <c>qa</c> the open editor) with the tasks of the page.</summary>
    public static async Task<CalendarModel> BuildAsync(HttpContext http, string page, IReadOnlyList<TaskRow> rows, DateOnly today, bool filtered, string returnUrl,
        Func<DateOnly, Task<QuickAddModel>> editor, bool showProject = false)
    {
        var request = http.Request;
        string? cal = request.Query["cal"], date = request.Query["date"], day = request.Query["day"];
        var mode = ProjectCalendar.ModeOf(cal ?? request.Cookies[Cookie]);
        if (cal is not null)
        {
            http.Response.Cookies.Append(Cookie, mode, new CookieOptions { MaxAge = TimeSpan.FromDays(365), HttpOnly = false, SameSite = SameSiteMode.Lax, IsEssential = true, Secure = request.IsHttps });
        }

        var anchor = Dates.ParseIso(date) ?? today;
        var days = TaskCalendar.Days(mode, anchor, today, rows);
        var chosen = Dates.ParseIso(day);
        var selected = chosen is { } c && days.Any(d => d.Date == c) ? c
            : days.Any(d => d.Date == today && d.InPeriod) ? today
            : days.First(d => d.InPeriod).Date;
        var (from, to) = ProjectCalendar.Range(mode, anchor);
        string PeriodUrl(string? m, DateOnly? at)
        {
            var query = request.Query.Where(kv => kv.Key is not ("cal" or "date" or "day" or "qa"))
                .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value.ToString())}").ToList();
            query.Add($"cal={m ?? mode}");
            if (at is { } a)
            {
                query.Add($"date={Dates.Iso(a)}");
            }

            return page + "?" + string.Join('&', query);
        }

        return new CalendarModel
        {
            Today = today,
            ReturnUrl = returnUrl,
            ShowProject = showProject,
            Mode = mode,
            Anchor = anchor,
            Title = mode == ProjectCalendar.Week
                ? (from.Month == to.Month ? Dates.MonthYear(from) : $"{Dates.Short(from)} – {Dates.Short(to)} {to.Year}")
                : Dates.MonthYear(anchor),
            Week = ProjectCalendar.WeekNumber(from),
            Days = days,
            Undated = rows.Where(r => r.DueDate is null && (filtered || r.Depth == 0)).ToList(),
            Selected = selected,
            Url = PeriodUrl,
            AddUrl = d => $"{PeriodUrl(mode, anchor)}&day={Dates.Iso(d)}&qa={DayEditorId}#{DayEditorId}",
            DayEditor = request.Query["qa"] == DayEditorId && chosen == selected && !filtered ? await editor(selected) : null,
        };
    }
}
