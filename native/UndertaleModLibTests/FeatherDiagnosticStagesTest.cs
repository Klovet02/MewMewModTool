using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherDiagnosticStagesTest
{
    [Fact]
    public async Task obsolete_analysis_stops_before_next_stage_and_disposes_enumerator()
    {
        int count = 0;
        bool disposed = false;
        bool current = true;
        IEnumerable<bool> stages()
        {
            try
            {
                count++;
                yield return true;
                count++;
                yield return true;
            }
            finally
            {
                disposed = true;
            }
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => FeatherDiagnosticStages.run(stages(), CancellationToken.None,
            () => current, () => { current = false; return Task.CompletedTask; }));
        Assert.Equal(1, count);
        Assert.True(disposed);
    }

    [Fact]
    public async Task cancellation_after_final_stage_prevents_publication()
    {
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => FeatherDiagnosticStages.run(new[] { true }, cancellation.Token,
            () => true, () => { cancellation.Cancel(); return Task.CompletedTask; }));
        int count = 0;
        await FeatherDiagnosticStages.run(new[] { true, true }, CancellationToken.None, () => true,
            () => { count++; return Task.CompletedTask; });
        Assert.Equal(2, count);
    }
}
