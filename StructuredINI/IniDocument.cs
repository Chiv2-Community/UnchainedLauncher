namespace StructuredINI;

public sealed record IniSection(string Name, IReadOnlyList<string> Lines);
public sealed record IniDocument(IReadOnlyList<IniSection> Sections, IReadOnlyList<string>? Trivia = null);