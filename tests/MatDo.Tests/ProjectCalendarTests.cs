using MatDo.Services;

namespace MatDo.Tests;

/// <summary>The calendar of a project (<see cref="ProjectCalendar"/>): the period of a month or a week, the paging, the later dates of a repeating task.</summary>
public sealed class ProjectCalendarTests
{
    private static readonly DateOnly Thursday = new(2026, 12, 10);

    private static TaskRow Row(long id, DateOnly? due, string? rule = null, TimeOnly? time = null, int priority = 4)
        => new(id, $"T{id}", null, priority, due, time, rule, null, false, null, 1, "P", "#808080", false, null, null, null, (int)id, DateTime.UtcNow, [], 0, 0, 0);

    [Fact]
    public void A_month_is_the_weeks_that_hold_it_from_monday_and_a_week_is_monday_to_sunday()
    {
        Assert.Equal((new DateOnly(2026, 11, 30), new DateOnly(2027, 1, 3)), ProjectCalendar.Range(ProjectCalendar.Month, Thursday));
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), ProjectCalendar.Range(ProjectCalendar.Week, Thursday));
        // a Sunday belongs to the week before it (ISO)
        Assert.Equal((new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 13)), ProjectCalendar.Range(ProjectCalendar.Week, new DateOnly(2026, 12, 13)));
        Assert.Equal(50, ProjectCalendar.WeekNumber(new DateOnly(2026, 12, 7)));
        Assert.Equal(53, ProjectCalendar.WeekNumber(new DateOnly(2026, 12, 28)));
    }

    [Fact]
    public void Paging_moves_a_month_or_a_week_and_anything_else_is_the_month()
    {
        Assert.Equal(new DateOnly(2027, 1, 1), ProjectCalendar.Step(ProjectCalendar.Month, Thursday, 1));
        Assert.Equal(new DateOnly(2026, 11, 1), ProjectCalendar.Step(ProjectCalendar.Month, new DateOnly(2026, 12, 31), -1));
        Assert.Equal(new DateOnly(2026, 12, 17), ProjectCalendar.Step(ProjectCalendar.Week, Thursday, 1));
        Assert.Equal(ProjectCalendar.Month, ProjectCalendar.ModeOf(null));
        Assert.Equal(ProjectCalendar.Month, ProjectCalendar.ModeOf("year"));
        Assert.Equal(ProjectCalendar.Week, ProjectCalendar.ModeOf("week"));
    }

    [Fact]
    public void A_repeating_task_shows_its_later_dates_in_the_period_until_its_end()
    {
        // every 3 days from today: 13, 16, 19 … up to 3 January (the end of the grid)
        Assert.Equal([13, 16, 19, 22, 25, 28, 31], ProjectCalendar.Occurrences("d:3", Thursday, new DateOnly(2026, 11, 30), new DateOnly(2027, 1, 3)).Where(d => d.Month == 12).Select(d => d.Day));
        // every Tuesday, ending on 22 December
        Assert.Equal([new DateOnly(2026, 12, 22)], ProjectCalendar.Occurrences("w:1:2;u=2026-12-22", new DateOnly(2026, 12, 15), Thursday, new DateOnly(2027, 1, 3)));
        // a rule that counts from the check-off has no later dates; neither has a task due after the period, or one without a rule
        Assert.Empty(ProjectCalendar.Occurrences("d:3;c", Thursday, Thursday, new DateOnly(2027, 1, 3)));
        Assert.Empty(ProjectCalendar.Occurrences("d:1", new DateOnly(2027, 2, 1), Thursday, new DateOnly(2027, 1, 3)));
        Assert.Empty(ProjectCalendar.Occurrences(null, Thursday, Thursday, new DateOnly(2027, 1, 3)));
        // a task overdue since last month still rolls into this one
        Assert.Contains(new DateOnly(2026, 12, 2), ProjectCalendar.Occurrences("w:1", new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 30), new DateOnly(2027, 1, 3)));
    }

    [Fact]
    public void The_days_hold_the_tasks_with_the_time_first_and_the_occurrences_marked()
    {
        var rows = new[]
        {
            Row(1, Thursday, priority: 1),
            Row(2, Thursday, time: new TimeOnly(9, 0)),
            Row(3, new DateOnly(2026, 12, 8), rule: "d:2"),
            Row(4, null),
            Row(5, new DateOnly(2027, 3, 1)),
        };
        var days = ProjectCalendar.Days(ProjectCalendar.Week, Thursday, Thursday, rows);
        Assert.Equal(7, days.Count);
        var thursday = days.Single(d => d.Date == Thursday);
        Assert.True(thursday.IsToday);
        Assert.Equal([2L, 1, 3], thursday.Items.Select(i => i.Row.Id));
        Assert.True(thursday.Items.Single(i => i.Row.Id == 3).Occurrence);
        Assert.False(days.Single(d => d.Date == new DateOnly(2026, 12, 8)).Items.Single().Occurrence);
        Assert.Equal(3, days.Sum(d => d.Items.Count(i => i.Row.Id == 3)));
        Assert.DoesNotContain(days, d => d.Items.Any(i => i.Row.Id is 4 or 5));
        Assert.All(days, d => Assert.True(d.InPeriod));
        Assert.Contains(ProjectCalendar.Days(ProjectCalendar.Month, Thursday, Thursday, rows), d => !d.InPeriod);
    }
}
