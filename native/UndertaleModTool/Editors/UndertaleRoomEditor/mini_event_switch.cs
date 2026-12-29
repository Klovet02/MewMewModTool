using System;
using System.Threading.Tasks;

namespace UndertaleModTool;

internal static class mini_event_switch
{
    internal static async Task<bool> commit_async(
        Task<bool> flush, Func<bool> stillCurrent, Action commit, TimeSpan timeout)
    {
        if (flush == null || stillCurrent == null || commit == null)
            return false;
        try
        {
            if (!await flush.WaitAsync(timeout))
                return false;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return false;
        }
        if (!stillCurrent())
            return false;
        commit();
        return true;
    }

    internal static async Task<bool> commit_async(
        Task<bool> flush, Func<bool> stillCurrent, Func<bool> commit, TimeSpan timeout)
    {
        if (commit == null)
            return false;
        bool committed = false;
        return await commit_async(flush, stillCurrent, () =>
        {
            committed = commit();
        }, timeout) && committed;
    }
}
