using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace UnityEditor.U2D.Aseprite
{
    internal static class SpriteNamePattern
    {
        const string k_FileToken = "{file}";
        const string k_GroupsToken = "{groups}";
        const string k_LayerToken = "{layer}";
        const string k_TagToken = "{tag}";
        const string k_FrameToken = "{frame}";
        const string k_GroupSeparator = "_";

        public static void Apply(string pattern, string fileName, bool isMerged, List<Layer> layers, IReadOnlyList<Tag> tags)
        {
            var hasFrameToken = pattern.Contains(k_FrameToken);
            foreach (var layer in layers)
            {
                // A merged import has one flattened layer, which has no groups or name of its own.
                var groups = isMerged ? string.Empty : GroupPath(layer, layers);
                var layerName = isMerged ? string.Empty : layer.name;
                var layerPattern = FormatLayer(pattern, fileName, groups, layerName);

                var cells = layer.cells;
                var cellTags = new Tag[cells.Count];
                var names = new string[cells.Count];
                var nameCounts = new Dictionary<string, int>();
                for (var i = 0; i < cells.Count; ++i)
                {
                    cellTags[i] = TagOf(cells[i].frameIndex, tags);
                    names[i] = FormatFrame(layerPattern, fileName, cellTags[i]?.name, string.Empty);
                    nameCounts.TryGetValue(names[i], out var count);
                    nameCounts[names[i]] = count + 1;
                }

                // The frame number is only written when sprites of this layer would otherwise share a name.
                for (var i = 0; i < cells.Count; ++i)
                {
                    var cell = cells[i];
                    if (nameCounts[names[i]] == 1)
                        cell.name = names[i];
                    else if (hasFrameToken)
                        cell.name = FormatFrame(layerPattern, fileName, cellTags[i]?.name, FrameInTag(cell.frameIndex, cellTags[i]).ToString());
                    else
                        cell.name = ImportUtilities.GetCellName(names[i], cell.frameIndex, cells.Count, false);
                    cells[i] = cell;
                }
            }
        }

        static string FormatLayer(string pattern, string fileName, string groups, string layerName)
        {
            var name = pattern.Replace(k_FileToken, fileName);
            name = ReplaceOptionalToken(name, k_GroupsToken, groups);
            return ReplaceOptionalToken(name, k_LayerToken, layerName);
        }

        static string FormatFrame(string layerPattern, string fileName, string tagName, string frame)
        {
            var name = ReplaceOptionalToken(layerPattern, k_TagToken, tagName);
            name = ReplaceOptionalToken(name, k_FrameToken, frame);
            return string.IsNullOrEmpty(name) ? fileName : name;
        }

        // Overlapping tags: the first one in Aseprite's tag list wins.
        static Tag TagOf(int frameIndex, IReadOnlyList<Tag> tags)
        {
            foreach (var tag in tags)
            {
                if (frameIndex >= tag.fromFrame && frameIndex < tag.toFrame)
                    return tag;
            }

            return null;
        }

        // Counts from 0 inside the frame's tag; an untagged frame keeps its number in the file.
        static int FrameInTag(int frameIndex, Tag tag) => tag == null ? frameIndex : frameIndex - tag.fromFrame;

        // An empty token takes one neighbouring separator with it, so that "{file}_{groups}_{layer}" has no "__" without groups.
        static string ReplaceOptionalToken(string pattern, string token, string value)
        {
            if (!string.IsNullOrEmpty(value))
                return pattern.Replace(token, value);

            var escapedToken = Regex.Escape(token);
            return Regex.Replace(pattern, $@"{escapedToken}[^\w{{]?|[^\w}}]{escapedToken}$", string.Empty);
        }

        static string GroupPath(Layer layer, List<Layer> layers)
        {
            var groups = new List<string>();
            var parent = layers.Find(x => x.index == layer.parentIndex);
            while (parent != null)
            {
                groups.Insert(0, parent.name);
                var parentIndex = parent.parentIndex;
                parent = layers.Find(x => x.index == parentIndex);
            }

            return string.Join(k_GroupSeparator, groups);
        }
    }
}
