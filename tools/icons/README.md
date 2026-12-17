# Icons

Melange uses [Lucide](https://lucide.dev) icons (ISC licence), vendored as `StreamGeometry`
resources in `src/Melange.Controls/Theme/Icons.axaml` and drawn by the `Icon` control at 16 px
with a 1.5 px stroke. Each icon's key is `Icon.` plus its name in Pascal case
(`zoom-in` → `Icon.ZoomIn`).

To add an icon, put its name in `icons.txt` and regenerate:

```sh
npm pack lucide-static && tar xzf lucide-static-*.tgz
python lucide.py package/icon-nodes.json icons.txt ../../src/Melange.Controls/Theme/Icons.axaml
```

Current source: lucide-static 1.94.0.
