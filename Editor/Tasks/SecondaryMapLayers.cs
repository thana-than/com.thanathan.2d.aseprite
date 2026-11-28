using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor.U2D.Common;
using UnityEngine;

namespace UnityEditor.U2D.Aseprite
{
    internal sealed class SecondaryMapLayers : IDisposable
    {
        readonly Dictionary<string, SecondaryMap> m_Maps = new();
        readonly Dictionary<int, Layer> m_LayersByIndex;
        readonly Dictionary<int, Dictionary<string, List<Layer>>> m_MapLayersByTarget = new();
        readonly Dictionary<UUID, Dictionary<string, List<Layer>>> m_MapLayersBySource = new();
        readonly List<Layer> m_ExtractedLayers = new();
        Dictionary<string, List<Layer>> m_MapLayersForAll = new();

        public IEnumerable<SecondaryMap> maps => m_Maps.Values;
        public bool isEmpty => m_Maps.Count == 0;

        SecondaryMapLayers(List<Layer> layers) => m_LayersByIndex = layers.ToDictionary(l => l.index);

        public static SecondaryMapLayers Extract(List<Layer> layers)
        {
            var result = new SecondaryMapLayers(layers);

            var roots = new Dictionary<Layer, List<SecondaryMap>>();
            foreach (var layer in layers)
            {
                var layerMaps = SecondaryMap.Parse(layer.tagText).ToList();
                if (layerMaps.Count > 0)
                    roots.Add(layer, layerMaps);
            }

            var extracted = new HashSet<int>();
            foreach (var (root, rootMaps) in roots)
            {
                if (result.Ancestors(root).Skip(1).Any(roots.ContainsKey))
                    continue;

                var subtree = result.SelfAndDescendants(root, layers).ToList();
                foreach (var layer in subtree)
                    extracted.Add(layer.index);

                var baseName = BaseName(root.sourceName ?? root.name);
                var targetIndex = root.parentIndex;
                if (!string.IsNullOrEmpty(baseName))
                {
                    var target = layers.Find(l => l.parentIndex == root.parentIndex && !roots.ContainsKey(l) && BaseName(l.sourceName ?? l.name) == baseName);
                    if (target == null)
                    {
                        Debug.LogWarning($"Secondary map layer \"{root.name}\" has no sibling layer named \"{baseName}\" to pair with.");
                        continue;
                    }
                    targetIndex = target.index;
                }

                var cellLayers = subtree.Where(l => l.layerType == LayerTypes.Normal).ToList();
                if (!result.m_MapLayersByTarget.TryGetValue(targetIndex, out var byMap))
                    result.m_MapLayersByTarget[targetIndex] = byMap = new Dictionary<string, List<Layer>>();

                foreach (var map in rootMaps)
                {
                    result.m_Maps.TryAdd(map.propertyName, map);
                    if (!byMap.TryGetValue(map.propertyName, out var list))
                        byMap[map.propertyName] = list = new List<Layer>();
                    list.AddRange(cellLayers);
                }
            }

            result.m_ExtractedLayers.AddRange(layers.Where(l => extracted.Contains(l.index)));
            layers.RemoveAll(l => extracted.Contains(l.index));
            return result;
        }

        public void Resolve(IReadOnlyList<Layer> colorLayers)
        {
            foreach (var layer in colorLayers)
            {
                var sources = layer.layerType == LayerTypes.Group
                    ? DescendantNormalLayers(layer, colorLayers)
                    : layer.layerType == LayerTypes.Normal ? new[] { layer } : Array.Empty<Layer>();
                m_MapLayersBySource[layer.uuid] = ResolveSources(sources);
            }

            m_MapLayersForAll = ResolveSources(colorLayers.Where(l => l.layerType == LayerTypes.Normal));
        }

        public NativeArray<Color32> Pack(SecondaryMap map, IReadOnlyList<Layer> outputLayers, IReadOnlyList<int2> imageSizes,
            RectInt[] spriteRects, Vector2Int[] uvTransforms, int spritePadding, int mosaicPadding, int packedWidth, int packedHeight)
        {
            Dictionary<int, List<Cell>> cellsPerFrame = null;
            Layer cellsFor = null;

            NativeArray<Color32> CompositeCell(Layer layer, Cell cell)
            {
                if (layer != cellsFor)
                {
                    cellsFor = layer;
                    if (!m_MapLayersBySource.TryGetValue(layer.uuid, out var byMap))
                        byMap = m_MapLayersForAll;
                    cellsPerFrame = byMap.TryGetValue(map.propertyName, out var mapLayers)
                        ? CellTasks.GetAllCellsPerFrame(mapLayers)
                        : null;
                }

                List<Cell> mapCells = null;
                cellsPerFrame?.TryGetValue(cell.frameIndex, out mapCells);
                return Composite(map.fill, cell.cellRect, mapCells);
            }

            return PackCells(map.fill, CompositeCell, outputLayers, imageSizes, spriteRects, uvTransforms, spritePadding, mosaicPadding, packedWidth, packedHeight);
        }

        internal delegate NativeArray<Color32> CellComposite(Layer outputLayer, Cell cell);

        internal static NativeArray<Color32> PackCells(Color32 fill, CellComposite composite, IReadOnlyList<Layer> outputLayers, IReadOnlyList<int2> imageSizes,
            RectInt[] spriteRects, Vector2Int[] uvTransforms, int spritePadding, int mosaicPadding, int packedWidth, int packedHeight)
        {
            var count = imageSizes.Count;
            var buffers = new NativeArray<Color32>[count];
            var widths = new int[count];
            var tightRects = new RectInt[count];

            var bufferIndex = 0;
            foreach (var layer in outputLayers)
            {
                foreach (var cell in layer.cells)
                {
                    if (bufferIndex >= count)
                        break;
                    buffers[bufferIndex++] = composite(layer, cell);
                }
            }

            for (; bufferIndex < count; ++bufferIndex)
                buffers[bufferIndex] = Filled(fill, imageSizes[bufferIndex].x * imageSizes[bufferIndex].y);

            for (var i = 0; i < count; ++i)
            {
                widths[i] = imageSizes[i].x;
                tightRects[i] = new RectInt(
                    spriteRects[i].position - uvTransforms[i],
                    spriteRects[i].size - new Vector2Int(spritePadding, spritePadding));
            }

            var packed = Filled(fill, packedWidth * packedHeight);
            ImagePacker.Blit(packed, spriteRects, packedWidth, buffers, tightRects, widths, mosaicPadding);

            foreach (var buffer in buffers)
                buffer.DisposeIfCreated();

            return packed;
        }

        internal static unsafe NativeArray<Color32> Filled(Color32 color, int length)
        {
            var buffer = new NativeArray<Color32>(length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            if (length > 0)
                UnsafeUtility.MemCpyReplicate(buffer.GetUnsafePtr(), &color, sizeof(Color32), length);
            return buffer;
        }

        public void Dispose()
        {
            foreach (var layer in m_ExtractedLayers)
            {
                foreach (var cell in layer.cells)
                    cell.image.DisposeIfCreated();
            }
        }

        Dictionary<string, List<Layer>> ResolveSources(IEnumerable<Layer> sources)
        {
            var resolved = new Dictionary<string, HashSet<Layer>>();
            foreach (var source in sources)
            {
                foreach (var targetIndex in Ancestors(source).Select(a => a.index).Append(-1))
                {
                    if (!m_MapLayersByTarget.TryGetValue(targetIndex, out var byMap))
                        continue;

                    foreach (var (propertyName, mapLayers) in byMap)
                    {
                        if (!resolved.TryGetValue(propertyName, out var set))
                            resolved[propertyName] = set = new HashSet<Layer>();
                        set.UnionWith(mapLayers);
                    }
                }
            }

            return resolved.ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(l => l.index).ToList());
        }

        IEnumerable<Layer> Ancestors(Layer layer)
        {
            for (var current = layer; current != null; current = m_LayersByIndex.GetValueOrDefault(current.parentIndex))
                yield return current;
        }

        IEnumerable<Layer> SelfAndDescendants(Layer layer, IReadOnlyList<Layer> layers)
        {
            yield return layer;
            foreach (var child in layers.Where(l => l.parentIndex == layer.index))
            {
                foreach (var descendant in SelfAndDescendants(child, layers))
                    yield return descendant;
            }
        }

        IEnumerable<Layer> DescendantNormalLayers(Layer layer, IReadOnlyList<Layer> layers) =>
            SelfAndDescendants(layer, layers).Skip(1).Where(l => l.layerType == LayerTypes.Normal);

        static string BaseName(string layerName) =>
            LayerTagParser.StripTag(LayerTagParser.StripTag(SecondaryMap.StripTags(layerName), LayerTag.Expand), LayerTag.Merge);

        static unsafe NativeArray<Color32> Composite(Color32 fill, RectInt rect, List<Cell> cells)
        {
            var output = Filled(fill, rect.width * rect.height);
            if (cells == null || cells.Count == 0)
                return output;

            var textures = new NativeArray<IntPtr>(cells.Count, Allocator.Temp);
            var cellRects = new NativeArray<RectInt>(cells.Count, Allocator.Temp);
            var blendModes = new NativeArray<BlendModes>(cells.Count, Allocator.Temp);
            for (var i = 0; i < cells.Count; ++i)
            {
                textures[i] = (IntPtr)cells[i].image.GetUnsafeReadOnlyPtr();
                cellRects[i] = cells[i].cellRect;
                blendModes[i] = cells[i].blendMode;
            }

            TextureTasks.BlendTextures(in textures, in cellRects, in blendModes, in rect, ref output);

            textures.Dispose();
            cellRects.Dispose();
            blendModes.Dispose();
            return output;
        }
    }
}
