namespace MatDo.Domain.Parsing;

/// <summary>
/// What a keyword of the quick add introduces ("Projekt EIMER", "Label Einkauf", "Priorität 1" ...): the kinds of keywords of a person. The numbers are
/// stored (MatDo's table Keyword, the settings of a list by the camelCase name): never change them.
/// </summary>
public enum KeywordKind
{
    Project = 1,
    Label = 2,
    Priority = 3,
    Description = 4,
    Deadline = 5,
    Section = 6,
}
