using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace UnityEditor.U2D.Aseprite
{
    internal sealed class ColorSetLayers
    {
        public const string NoSet = "none";
        public const string NamesSuffix = "_ColorSets";
        const int k_MaxSets = 255;
        const byte k_CoverageAlpha = 128;

        public static readonly SecondaryMap Map = SecondaryMap.Generated("_ColorSetMap");

        static readonly Regex k_Tag = new(@"#color:(\w+)", RegexOptions.IgnoreCase);
        static readonly Regex k_TagWithSpace = new(@"\s*#color:\w+", RegexOptions.IgnoreCase);
        static readonly Color32 k_NoSetColor = new(0, 0, 0, 0);

        sealed class Coverage
        {
            public RectInt rect;
            public int additiveSortOrder;
            public bool[] covered;
        }

        sealed class Source
        {
            public int sortIndex;
            public Color32 color;
            public readonly Dictionary<int, Coverage> byFrame = new();
        }

        readonly Dictionary<Layer, string> m_SetByLayer;
        readonly HashSet<string> m_Sets;
        readonly string m_AssetPath;
        readonly Dictionary<UUID, List<Source>> m_SourcesByOutput = new();
        List<Source> m_SourcesForAll = new();
        Dictionary<string, byte> m_NumberBySet = new();

        public bool isEmpty => m_Sets.Count == 0;

        ColorSetLayers(Dictionary<Layer, string> setByLayer, string assetPath)
        {
            m_SetByLayer = setByLayer;
            m_Sets = setByLayer.Values.Where(set => set != null).ToHashSet();
            m_AssetPath = assetPath;
        }

        public static ColorSetLayers Read(List<Layer> layers, string assetPath)
        {
            var layersByIndex = layers.ToDictionary(l => l.index);
            var ownTags = new Dictionary<int, string>();
            foreach (var layer in layers)
            {
                var tag = ReadOwnTag(layer, assetPath);
                if (tag != null)
                    ownTags[layer.index] = tag;
                StripTagFromNames(layer);
            }

            var setByLayer = layers
                .Where(l => l.layerType == LayerTypes.Normal)
                .ToDictionary(l => l, l => NearestTag(l, layersByIndex, ownTags));

            return new ColorSetLayers(setByLayer, assetPath);
        }

        public string[] Number()
        {
            var numberedSets = m_Sets.OrderBy(set => set, StringComparer.Ordinal).ToArray();
            if (numberedSets.Length > k_MaxSets)
            {
                Debug.LogWarning($"{m_AssetPath}: {numberedSets.Length} color sets is past the limit of {k_MaxSets}; these are left out of the color set map: {string.Join(", ", numberedSets.Skip(k_MaxSets))}");
                numberedSets = numberedSets.Take(k_MaxSets).ToArray();
            }

            m_NumberBySet = numberedSets
                .Select((set, index) => (set, number: (byte)(index + 1)))
                .ToDictionary(entry => entry.set, entry => entry.number);
            return numberedSets;
        }

        public void Resolve(IReadOnlyList<Layer> colorLayers)
        {
            var sourceByLayer = new Dictionary<Layer, Source>();
            foreach (var layer in colorLayers.Where(l => l.layerType == LayerTypes.Normal))
            {
                var source = CreateSource(layer);
                if (source != null)
                    sourceByLayer[layer] = source;
            }

            foreach (var layer in colorLayers)
            {
                var outputSources = layer.layerType == LayerTypes.Group
                    ? DescendantNormalLayers(layer, colorLayers)
                    : new[] { layer };
                m_SourcesByOutput[layer.uuid] = outputSources
                    .Where(sourceByLayer.ContainsKey)
                    .Select(l => sourceByLayer[l])
                    .ToList();
            }

            m_SourcesForAll = colorLayers
                .Where(sourceByLayer.ContainsKey)
                .Select(l => sourceByLayer[l])
                .ToList();
        }

        public NativeArray<Color32> Pack(IReadOnlyList<Layer> outputLayers, IReadOnlyList<int2> imageSizes,
            RectInt[] spriteRects, Vector2Int[] uvTransforms, int spritePadding, int mosaicPadding, int packedWidth, int packedHeight)
        {
            return SecondaryMapLayers.PackCells(k_NoSetColor, CompositeCell, outputLayers, imageSizes, spriteRects, uvTransforms, spritePadding, mosaicPadding, packedWidth, packedHeight);
        }

        NativeArray<Color32> CompositeCell(Layer outputLayer, Cell cell)
        {
            if (!m_SourcesByOutput.TryGetValue(outputLayer.uuid, out var sources))
                sources = m_SourcesForAll;

            var rect = cell.cellRect;
            var output = SecondaryMapLayers.Filled(k_NoSetColor, rect.width * rect.height);

            var drawOrder = sources
                .Where(source => source.byFrame.ContainsKey(cell.frameIndex))
                .Select(source => (source, coverage: source.byFrame[cell.frameIndex]))
                .OrderBy(entry => entry.source.sortIndex + entry.coverage.additiveSortOrder)
                .ThenBy(entry => entry.coverage.additiveSortOrder);

            foreach (var (source, coverage) in drawOrder)
                Stamp(output, rect, coverage, source.color);

            return output;
        }

        Source CreateSource(Layer layer)
        {
            var set = m_SetByLayer.GetValueOrDefault(layer);
            var number = set != null ? m_NumberBySet.GetValueOrDefault(set) : (byte)0;
            if (number == 0 && layer.blendMode != BlendModes.Normal)
                return null;

            var source = new Source
            {
                sortIndex = layer.index,
                color = number == 0 ? k_NoSetColor : ColorFor(number)
            };

            foreach (var cell in layer.cells)
                source.byFrame[cell.frameIndex] = CoverageOf(cell);

            foreach (var linkedCell in layer.linkedCells)
            {
                if (source.byFrame.TryGetValue(linkedCell.linkedToFrame, out var linkedCoverage))
                    source.byFrame[linkedCell.frameIndex] = linkedCoverage;
            }

            return source;
        }

        static Coverage CoverageOf(Cell cell)
        {
            var covered = new bool[cell.image.Length];
            for (var i = 0; i < covered.Length; ++i)
                covered[i] = cell.image[i].a >= k_CoverageAlpha;

            return new Coverage
            {
                rect = cell.cellRect,
                additiveSortOrder = cell.additiveSortOrder,
                covered = covered
            };
        }

        static void Stamp(NativeArray<Color32> output, RectInt outputRect, Coverage coverage, Color32 color)
        {
            var inRect = coverage.rect;
            for (var y = 0; y < inRect.height; ++y)
            {
                var outY = y + inRect.y - outputRect.y;
                if (outY < 0 || outY >= outputRect.height)
                    continue;

                var inRow = (inRect.height - 1 - y) * inRect.width;
                var outRow = outY * outputRect.width;
                for (var x = 0; x < inRect.width; ++x)
                {
                    var outX = x + inRect.x - outputRect.x;
                    if (outX < 0 || outX >= outputRect.width || !coverage.covered[inRow + x])
                        continue;
                    output[outRow + outX] = color;
                }
            }
        }

        static Color32 ColorFor(byte number)
        {
            Color32 preview = Color.HSVToRGB(number * 0.618034f % 1f, 0.7f, 1f);
            return new Color32(number, preview.g, preview.b, 255);
        }

        static string ReadOwnTag(Layer layer, string assetPath)
        {
            var fromName = FirstTag(layer.name);
            var fromUserData = FirstTag(layer.userData);
            if (fromName != null && fromUserData != null && fromName != fromUserData)
                Debug.LogWarning($"{assetPath}: layer \"{layer.sourceName}\" has color set \"{fromName}\" in its name and \"{fromUserData}\" in its user data. The name wins.");
            return fromName ?? fromUserData;
        }

        static string FirstTag(string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            var match = k_Tag.Match(text);
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
        }

        static void StripTagFromNames(Layer layer)
        {
            if (string.IsNullOrEmpty(layer.name) || !k_Tag.IsMatch(layer.name))
                return;

            var taggedName = layer.name;
            layer.name = k_TagWithSpace.Replace(taggedName, string.Empty).Trim();
            for (var i = 0; i < layer.cells.Count; ++i)
            {
                var cell = layer.cells[i];
                if (cell.name != taggedName)
                    continue;
                cell.name = layer.name;
                layer.cells[i] = cell;
            }
        }

        static string NearestTag(Layer layer, IReadOnlyDictionary<int, Layer> layersByIndex, IReadOnlyDictionary<int, string> ownTags)
        {
            for (var current = layer; current != null; current = layersByIndex.GetValueOrDefault(current.parentIndex))
            {
                if (ownTags.TryGetValue(current.index, out var tag))
                    return tag == NoSet ? null : tag;
            }
            return null;
        }

        static IEnumerable<Layer> DescendantNormalLayers(Layer group, IReadOnlyList<Layer> layers)
        {
            foreach (var child in layers.Where(l => l.parentIndex == group.index))
            {
                if (child.layerType == LayerTypes.Normal)
                    yield return child;
                else if (child.layerType == LayerTypes.Group)
                {
                    foreach (var descendant in DescendantNormalLayers(child, layers))
                        yield return descendant;
                }
            }
        }
    }
}
