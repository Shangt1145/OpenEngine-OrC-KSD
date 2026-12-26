using Orc.UI.Contracts;

namespace Kards.Ui.OrcxBridge;

/// <summary>Public presentation snapshot of a resolved v5 action.</summary>
public sealed record OrcxCue(string Kind, string? Source, string? Target, int Amount, UiCardView? Card, int? Remaining = null);
public sealed record OrcxSequence(IReadOnlyList<OrcxCue> Cues, UiMatchView After);
