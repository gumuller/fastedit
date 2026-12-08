using FastEdit.Models;
using FastEdit.Services;

namespace FastEdit.Tests;

public class LineFilterServiceTests
{
    [Fact]
    public void EvaluateLine_ExcludeOnlyFilters_KeepsNonExcludedLinesVisible()
    {
        var service = new LineFilterService();
        service.AddFilter(new LineFilter { Pattern = "DEBUG", IsExcluding = true, IsEnabled = true });

        var excluded = service.EvaluateLine("2026-01-01 DEBUG noisy message");
        var kept = service.EvaluateLine("2026-01-01 ERROR real problem");

        Assert.True(excluded.MatchesExclude);
        Assert.False(excluded.IsVisible);

        Assert.False(kept.MatchesExclude);
        Assert.True(kept.IsVisible);
        Assert.Null(kept.MatchingFilter);
    }

    [Fact]
    public void EvaluateLine_IncludeAndExcludeFilters_ExcludeWins()
    {
        var service = new LineFilterService();
        service.AddFilter(new LineFilter { Pattern = "ERROR", IsExcluding = false, IsEnabled = true });
        service.AddFilter(new LineFilter { Pattern = "ignored", IsExcluding = true, IsEnabled = true });

        var excludedError = service.EvaluateLine("ERROR ignored warning");
        var realError = service.EvaluateLine("ERROR real failure");
        var unrelated = service.EvaluateLine("INFO startup");

        Assert.False(excludedError.IsVisible);
        Assert.True(realError.IsVisible);
        Assert.False(unrelated.IsVisible);
    }

    [Fact]
    public void RemoveFilter_UnsubscribesFromFilterPropertyChanges()
    {
        var service = new LineFilterService();
        var filter = new LineFilter { Pattern = "WARN", IsEnabled = true };
        service.AddFilter(filter);

        var notifications = 0;
        service.FiltersChanged += () => notifications++;

        service.RemoveFilter(filter);
        notifications = 0;

        filter.Pattern = "ERROR";

        Assert.Equal(0, notifications);
    }
}
