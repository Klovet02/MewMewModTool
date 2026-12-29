using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace UndertaleModTool.Collaboration
{
    internal static class RenameReceipt
    {
        private static readonly ConditionalWeakTable<object, ConcurrentDictionary<string, byte>>
            Applied = new();

        private static string Hash(string manifest) =>
            Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(manifest ?? string.Empty)));

        internal static void Mark(object win, string manifest)
        {
            ArgumentNullException.ThrowIfNull(win);
            Applied.GetValue(win, _ => new ConcurrentDictionary<string, byte>())
                .TryAdd(Hash(manifest), 0);
        }

        internal static bool Contains(object win, string manifest) =>
            win != null && Applied.TryGetValue(win, out var receipts) &&
            receipts.ContainsKey(Hash(manifest));
    }
}
