# 2D Aseprite Importer (Than Fork)

Fork of Unity's `com.unity.2d.aseprite` from upstream 3.0.2.

---

## Fixes

### Same import on every OS
Upstream builds layer and tile set ids from `string.GetHashCode`, which gives different numbers on Windows, macOS and Linux. A file saved on one OS and imported on another lost its layers, gave every sprite a new id and broke sprite references in prefabs. Ids now use a fixed hash. Importer version 5 matches the old ids once, so run the first import on the OS that last saved the meta files and commit them.

When a change alters what the importer writes, raise the version in the `ScriptedImporter` attribute, or other machines keep results made by older code.

---

## Added Features

### Per-Layer Animators
Generates a separate AnimatorController per layer instead of one shared controller on the root.

---

### Animation Image Target (UI Mode)
Generates the prefab hierarchy using `Image` components and `RectTransform` instead of `SpriteRenderer`. Intended for UI canvases.

---

### UI Components
Adds `ImageSpriteLayout` to each layer GameObject, so its pivot and native size follow the current sprite. Each is set per axis, and native size has a per-axis multiplier (default 1). Only available in UI mode.

---

### Sprite Name Pattern
Sets a naming convention for generated sprites using these tokens, e.g. `{file}_{groups}_{layer}`. Leave it empty for the default names.

| Token | Becomes |
|---|---|
| `{file}` | The file name. |
| `{groups}` | The layer's group path, nested groups joined with `_`. Empty in merged imports. |
| `{layer}` | The layer name. Empty in merged imports. |
| `{tag}` | The name of the animation tag the frame is in. Empty for untagged frames. When tags overlap, the first one in Aseprite's tag list wins. |
| `{frame}` | The frame's number inside its tag, counting from 0 (an untagged frame uses its number in the file). |

An empty token drops one neighbouring separator, so `{file}_{tag}` on an untagged frame gives `{file}`, not `{file}_`.

A frame number is only written when sprites of the same layer would otherwise share a name. It goes where `{frame}` is, or, without `{frame}`, as a `_Frame_N` suffix (N = frame number in the file). So without `{tag}`, a multi-frame layer is numbered as before. With `{tag}`, a one-frame tag gives a single sprite named after the tag, and a longer tag numbers its frames: `{tag}_{frame}` gives `walk_0`, `walk_1`, and `idle` for a one-frame `idle` tag.

Renaming doesn't break references, since sprites are identified by ID. Applies to Animated Sprite mode, not to tiles or Sprite Sheet sprites.

---

### Default Material
Assigns a material to the generated `SpriteRenderer`s or `Image`s. Leave it empty for Unity's default.

---

### Sprite Atlas Generation
Packs all sprites into a `SpriteAtlas` asset on import.

---

### Layer Name Tags (Shallow Merge mode)

Tags placed in Aseprite layer names control how groups are imported. Tags are case-insensitive.

#### `#EXPAND` / `#EXP`
By default, Shallow Merge collapses every group into a single merged sprite. Tagging a group with `#EXPAND` or `#EXP` opts it out of merging. Its direct children are each processed individually using the same rules: normal layers pass through, untagged sub-groups merge, tagged sub-groups expand further.

The tag is stripped from the layer name in the output.

```
Characters #EXPAND      <- expands
  Head                  <- passes through as individual sprite
  Body                  <- no tag, merges into one sprite
    Torso
    Legs
```

**Requires:** Layer Import Mode set to Shallow Merge.

---

### Preserve Group Hierarchy
When using `#EXPAND` tags, this toggle makes expanded groups appear as empty transforms in the generated prefab. Without it, expanded children are placed flat under the root.

Animation clip paths automatically reflect the hierarchy when using a single shared animator.

**Requires:** Layer Import Mode set to Shallow Merge.

---

### Tags in Layer User Data
Every layer tag also works in the layer's (or group's) User Data text in Aseprite (Layer Properties), so names can stay clean. If a color set is given in both the name and the user data, the name wins and the importer warns.

A secondary map layer pairs with the sibling layer of the same name as written in Aseprite, so a map tagged through user data keeps its art layer's name.

---

### Color Sets
Tag a layer or group `#COLOR:<set>` (e.g. `#COLOR:skin`) to build a `_ColorSetMap` secondary texture. Each pixel records which set the topmost visible layer there belongs to, so a shader can recolor parts of one merged sprite while the art keeps its painted colors and shading.

- A group's tag covers every layer inside it; a layer's own tag overrides it. `#COLOR:none` opts a layer out.
- Untagged layers keep their painted color. An untagged layer with a non-Normal blend mode doesn't clear the set below it.
- A pixel belongs to a layer when its alpha is at least 128.
- Red + green hold the set's 16-bit id: an FNV-1a hash of the lower-cased set name, folded to 16 bits (0 means no set, so a 0 hash becomes 1). Alpha 0 means no set. The same name gets the same id in every file. Two names in one file that share an id get a warning.
- The map is uncompressed, point filtered, with no mipmaps, so ids read back exactly.
- The importer inspector's Layer Import section lists the file's sets. Scripts read them through `AsepriteImporter.colorSets`.

```
Body #COLOR:skin
  Back Legs
  Head
  Eyes #COLOR:eyes
Shell #COLOR:shell
Outline                 <- untagged, keeps its color
```

---

## Layer Tag Reference

| Tag | Shorthand | Applies To | Effect |
|-----|-----------|------------|--------|
| `#EXPAND` | `#EXP` | Groups (Shallow Merge) | Descend into group instead of merging |
| `#MERGE` | | Groups (Shallow Merge, Expand Groups By Default) | Merge this group anyway |
| `#NORMAL` | `#NRM` | Map layers | Painted normal map, packed into `_NormalMap` |
| `#MASK` | | Map layers | Painted mask, packed into `_MaskTex` |
| `#MAP:<name>` | | Map layers | Painted map, packed into a secondary texture named `<name>` |
| `#COLOR:<set>` | | Layers and groups | Color set for `_ColorSetMap`; `none` opts out |

All tags also work in the layer's User Data text.
