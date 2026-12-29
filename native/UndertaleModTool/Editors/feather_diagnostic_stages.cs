using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace UndertaleModTool;

internal static class FeatherDiagnosticStages
{
    internal static async Task run(IEnumerable<bool> stages, CancellationToken cancellation, Func<bool> isCurrent, Func<Task> yield)
    {
        using var enumerator = stages.GetEnumerator();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (isCurrent != null && !isCurrent())
                throw new OperationCanceledException();
            if (!enumerator.MoveNext())
                break;
            await yield();
        }
        cancellation.ThrowIfCancellationRequested();
        if (isCurrent != null && !isCurrent())
            throw new OperationCanceledException();
    }
}
