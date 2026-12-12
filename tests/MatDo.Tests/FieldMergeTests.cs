using MatDo.Services;

namespace MatDo.Tests;

/// <summary>The merge per field of the pages (<see cref="FieldMerge"/>): what the person did not change keeps what is stored now.</summary>
public sealed class FieldMergeTests
{
    private static readonly DateTime Drawn = new(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

    private static Dictionary<string, string> F(string name, string description, string priority) => new() { ["Name"] = name, ["Description"] = description, ["Priority"] = priority };

    [Fact]
    public void A_field_the_person_left_takes_the_stored_value_and_a_field_they_changed_wins()
    {
        var shown = FieldMerge.Write(F("Bericht", "Entwurf", "4"));
        var theirs = FieldMerge.Theirs(shown, FieldMerge.Stamp(Drawn), Drawn.AddMinutes(1), F("Bericht fertig", "Entwurf", "1"), F("Bericht", "vom PC", "2"));
        Assert.Equal(["Description"], theirs);
    }

    [Fact]
    public void Nothing_is_merged_when_the_record_did_not_change_or_the_page_sent_nothing_it_showed()
    {
        var shown = FieldMerge.Write(F("Bericht", "Entwurf", "4"));
        Assert.Empty(FieldMerge.Theirs(shown, FieldMerge.Stamp(Drawn), Drawn, F("Bericht", "Entwurf", "4"), F("Bericht", "vom PC", "4")));
        Assert.Empty(FieldMerge.Theirs(string.Empty, null, Drawn, F("Bericht", "Entwurf", "4"), F("Bericht", "vom PC", "4")));
        Assert.Empty(FieldMerge.Theirs("{not json", "1", Drawn, F("Bericht", "Entwurf", "4"), F("Bericht", "vom PC", "4")));
    }

    [Fact]
    public void Blanks_around_a_value_and_the_kind_of_line_end_are_no_change()
    {
        var shown = FieldMerge.Write(F("Bericht", "Zeile 1\nZeile 2", "4"));
        var theirs = FieldMerge.Theirs(shown, "0", Drawn, F(" Bericht ", "Zeile 1\r\nZeile 2", "4"), F("Bericht neu", "Zeile 1\nZeile 2\nvom PC", "4"));
        Assert.Equal(["Name", "Description"], theirs);
    }

    [Fact]
    public void Ids_are_one_value_sorted_for_labels_and_in_order_for_a_rotation()
    {
        Assert.Equal("3,5,9", FieldMerge.Ids(" 9, 3,,5", sorted: true));
        Assert.Equal("9,3,5", FieldMerge.Ids("9,3, 5", sorted: false));
        Assert.Equal(string.Empty, FieldMerge.Ids("", sorted: true));
    }
}
