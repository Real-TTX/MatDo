namespace MatDo.Services;

/// <summary>One list of tasks on a page (a page can have several: the sections of a project, the days of the upcoming view).</summary>
public sealed class TaskListModel
{
    public required string Id { get; init; }

    public required IReadOnlyList<TaskRow> Rows { get; init; }

    public required DateOnly Today { get; init; }

    public required string ReturnUrl { get; init; }

    /// <summary>The project of each task is shown at its right (not in the list of one project).</summary>
    public bool ShowProject { get; init; } = true;

    /// <summary>The rows can be moved by drag and drop (a list in manual order).</summary>
    public bool Reorder { get; init; }

    /// <summary>The date is left out where the list is the date already (a day of the upcoming view).</summary>
    public bool ShowDate { get; init; } = true;

    /// <summary>What the list says when it is empty; null: nothing at all.</summary>
    public string? Empty { get; init; }

    /// <summary>A column of the board of a project (<c>Projects/_Board</c>): the rows are cards that board.js drags between the columns by their handle (and
    /// with a mouse by the card), not the toolkit's reordering and no swipes (a sideways swipe moves the board); the priority is written on the card. The
    /// section the column stands for (null: the tasks without a section) is <see cref="Section"/>.</summary>
    public bool Board { get; init; }

    public long? Section { get; init; }

    /// <summary>A column of the board of all tasks stands for a project: a card dropped there moves to it (views.js); its place is the one of the sorting.</summary>
    public long? BoardProject { get; init; }
}
