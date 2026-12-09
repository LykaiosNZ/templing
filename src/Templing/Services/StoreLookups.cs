using Templing.Models;

namespace Templing.Services;

/// <summary>
/// <see cref="DataStore"/>'s lookups over one state of its lists: logs by piece and by plan, pieces by id, and each piece's
/// stats. Each is built when first asked for (often only for the cards on screen) and kept, so Home, Library, Stats and the
/// Metronome share them and screens don't scan every log for every piece (pieces × logs). The store starts a new one after
/// every change, so nothing here is ever stale or cleared by hand.
/// </summary>
internal sealed class StoreLookups(IReadOnlyList<Piece> pieces, IReadOnlyList<PracticeLog> logs)
{
    private static readonly List<PracticeLog> NoLogs = new();

    private Dictionary<string, List<PracticeLog>>? _logsByPiece, _logsByPlan;
    private Dictionary<string, Piece>? _pieceById;
    // stats depend on the piece's goal and unit as well as its logs, so they're kept for the same Piece object only:
    // an unsaved copy may differ
    private readonly Dictionary<string, (Piece of, PieceStats stats)> _stats = new();
    private readonly Dictionary<string, (Piece of, PracticeLog? log)> _lastRated = new();
    private readonly Dictionary<string, (Piece of, List<SectionStats> parts)> _parts = new();

    public Piece? Piece(string? id) =>
        id is null ? null : (_pieceById ??= pieces.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First())).GetValueOrDefault(id);

    public IReadOnlyList<PracticeLog> LogsFor(string? pieceId) =>
        pieceId is null ? NoLogs
        : (_logsByPiece ??= logs.Where(l => l.PieceId != null).OrderBy(l => l.Date).GroupBy(l => l.PieceId!).ToDictionary(g => g.Key, g => g.ToList()))
            .GetValueOrDefault(pieceId, NoLogs);

    public IReadOnlyList<PracticeLog> LogsForPlan(string? planId) =>
        planId is null ? NoLogs
        : (_logsByPlan ??= logs.Where(l => l.PlanId != null).OrderBy(l => l.Date).GroupBy(l => l.PlanId!).ToDictionary(g => g.Key, g => g.ToList()))
            .GetValueOrDefault(planId, NoLogs);

    public PieceStats StatsFor(Piece piece) =>
        _stats.TryGetValue(piece.Id, out var c) && c.of == piece ? c.stats : (_stats[piece.Id] = (piece, Stats.ForPiece(piece, LogsFor(piece.Id)))).stats;

    public PracticeLog? LastRatedFor(Piece piece) =>
        _lastRated.TryGetValue(piece.Id, out var c) && c.of == piece ? c.log : (_lastRated[piece.Id] = (piece, Stats.LastRated(piece, LogsFor(piece.Id)))).log;

    public List<SectionStats> PartsFor(Piece piece) =>
        _parts.TryGetValue(piece.Id, out var c) && c.of == piece ? c.parts : (_parts[piece.Id] = (piece, Stats.ForSections(piece, LogsFor(piece.Id)))).parts;
}
