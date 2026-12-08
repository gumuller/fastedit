using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace FastEdit.Services;

/// <summary>
/// Computes side-by-side diffs between two text inputs.
/// </summary>
public class DiffService
{
    public DiffResult ComputeDiff(string leftText, string rightText, bool ignoreWhitespace = false)
    {
        var diffBuilder = new SideBySideDiffBuilder(new Differ());
        var diffModel = diffBuilder.BuildDiffModel(leftText, rightText, ignoreWhitespace);

        var leftLines = new List<DiffLine>(diffModel.OldText.Lines.Count);
        var rightLines = new List<DiffLine>(diffModel.NewText.Lines.Count);

        for (int i = 0; i < diffModel.OldText.Lines.Count; i++)
        {
            var line = diffModel.OldText.Lines[i];
            leftLines.Add(new DiffLine(i + 1, line.Text ?? "", line.Type, ExtractSubPieces(line)));
        }

        for (int i = 0; i < diffModel.NewText.Lines.Count; i++)
        {
            var line = diffModel.NewText.Lines[i];
            rightLines.Add(new DiffLine(i + 1, line.Text ?? "", line.Type, ExtractSubPieces(line)));
        }

        int changeCount = leftLines.Count(l => l.Type != ChangeType.Unchanged)
                        + rightLines.Count(l => l.Type != ChangeType.Unchanged);

        var hunkStartLines = ComputeHunkStartLines(leftLines, rightLines);

        return new DiffResult(leftLines, rightLines, changeCount, hunkStartLines);
    }

    private static IReadOnlyList<DiffSubPiece> ExtractSubPieces(DiffPiece line)
    {
        if (line.SubPieces == null || line.SubPieces.Count == 0)
            return Array.Empty<DiffSubPiece>();

        var result = new List<DiffSubPiece>();
        int offset = 0;
        foreach (var piece in line.SubPieces)
        {
            var text = piece.Text ?? string.Empty;
            if (text.Length > 0 && piece.Type != ChangeType.Unchanged && piece.Type != ChangeType.Imaginary)
                result.Add(new DiffSubPiece(offset, text.Length, piece.Type));
            offset += text.Length;
        }
        return result;
    }

    private static IReadOnlyList<int> ComputeHunkStartLines(
        IReadOnlyList<DiffLine> leftLines,
        IReadOnlyList<DiffLine> rightLines)
    {
        var hunks = new List<int>();
        var maxLines = Math.Max(leftLines.Count, rightLines.Count);
        var inHunk = false;

        for (var i = 0; i < maxLines; i++)
        {
            var leftChanged = i < leftLines.Count && leftLines[i].Type != ChangeType.Unchanged;
            var rightChanged = i < rightLines.Count && rightLines[i].Type != ChangeType.Unchanged;
            var isChanged = leftChanged || rightChanged;

            if (isChanged && !inHunk)
            {
                hunks.Add(i + 1);
                inHunk = true;
            }
            else if (!isChanged)
            {
                inHunk = false;
            }
        }

        return hunks;
    }
}

public record DiffSubPiece(int Offset, int Length, ChangeType Type);

public record DiffLine(
    int LineNumber,
    string Text,
    ChangeType Type,
    IReadOnlyList<DiffSubPiece>? SubPieces = null);

public record DiffResult(
    IReadOnlyList<DiffLine> LeftLines,
    IReadOnlyList<DiffLine> RightLines,
    int ChangeCount,
    IReadOnlyList<int>? HunkStartLines = null)
{
    public string LeftText => string.Join("\n", LeftLines.Select(l => l.Text));
    public string RightText => string.Join("\n", RightLines.Select(l => l.Text));
    public IReadOnlyList<int> Hunks => HunkStartLines ?? Array.Empty<int>();
    public IReadOnlyList<(int LineNum, ChangeType Type)> LeftDiffLines =>
        LeftLines.Where(l => l.Type != ChangeType.Unchanged).Select(l => (l.LineNumber, l.Type)).ToList();
    public IReadOnlyList<(int LineNum, ChangeType Type)> RightDiffLines =>
        RightLines.Where(l => l.Type != ChangeType.Unchanged).Select(l => (l.LineNumber, l.Type)).ToList();
}
