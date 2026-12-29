internal static class feather_autoscan
{
    internal const int MaxAutomaticSourceLength = 128 * 1024;

    internal static bool ShouldAnalyze(int sourceLength, bool explicitlyRequested)
        => explicitlyRequested || sourceLength < MaxAutomaticSourceLength;
}
