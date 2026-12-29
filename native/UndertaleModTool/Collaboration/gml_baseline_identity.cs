using System;
using System.Security.Cryptography;
using System.Text;
using UndertaleModLib;

namespace UndertaleModTool.Collaboration
{
    internal static class GmlBaselineIdentity
    {
        internal static string Calculate(UndertaleData data, bool includeExtensions = false)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));
            var b = new StringBuilder();
            b.Append("rooms\n");
            for (int i = 0; i < data.Rooms.Count; i++)
            {
                var room = data.Rooms[i];
                b.Append(i).Append('|').Append(room?.Name?.Content ?? "").Append('\n');
                if (room == null)
                    continue;
                if (room.GameObjects != null)
                    foreach (var obj in room.GameObjects)
                        b.Append("i|").Append(obj != null ? obj.InstanceID : 0).Append('\n');
                if (room.Layers != null)
                    foreach (var layer in room.Layers)
                        b.Append("l|").Append(layer != null ? layer.LayerId : 0).Append('\n');
            }
            b.Append("objects\n");
            for (int i = 0; i < data.GameObjects.Count; i++)
                b.Append(i).Append('|').Append(data.GameObjects[i]?.Name?.Content ?? "").Append('\n');
            b.Append("sprites\n");
            for (int i = 0; i < data.Sprites.Count; i++)
                b.Append(i).Append('|').Append(data.Sprites[i]?.Name?.Content ?? "").Append('\n');
            b.Append("scripts\n");
            for (int i = 0; i < data.Scripts.Count; i++)
                b.Append(i).Append('|').Append(data.Scripts[i]?.Name?.Content ?? "").Append('\n');
            if (includeExtensions)
            {
                b.Append("extensions\n");
                if (data.Extensions != null)
                    for (int i = 0; i < data.Extensions.Count; i++)
                        b.Append(i).Append('|').Append(data.Extensions[i]?.Name?.Content ?? "").Append('\n');
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.ToString())))
                .ToLowerInvariant();
        }
    }
}
