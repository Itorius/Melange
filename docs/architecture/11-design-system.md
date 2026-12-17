# Design system

Melange keeps Avalonia's Fluent theme as the control base and layers its own design tokens on
top. The full plan (workbench shell, commands, docking) is the
[UI modernization spec](https://claude.ai/artifact/WfmunBQ9soxsyVmBQruqkn); this page records
what the code relies on.

## Where the theme lives

- `src/Melange.Controls/Theme/Tokens.axaml`: every Melange token, with a `Light` and a `Dark`
  theme dictionary for colours and shared values for type, spacing and shape.
- `src/Melange.Controls/Theme/MelangeTheme.axaml`: `FluentTheme` recoloured with the tokens
  (accent, region and error colours) plus the window defaults. Apps include it instead of
  `FluentTheme`:

  ```xml
  <StyleInclude Source="avares://Melange.Controls/Theme/MelangeTheme.axaml" />
  ```

The app's `RequestedThemeVariant` is `Default`, so it follows the OS light or dark mode and
switches live. Views must use `DynamicResource` for tokens so a switch reaches them.

## Rules

- No AXAML outside `src/Melange.Controls/Theme/` names a hex colour.
  `ThemeRulesTests` in `Melange.Architecture.Tests` checks it.
- Every text token passes WCAG AA (4.5:1) on Background, Surface and Surface raised, in both
  variants; `ThemeTests` in `Melange.Controls.Tests` computes the ratios.
- The Fluent palette in `MelangeTheme.axaml` repeats a few token values; a test keeps them equal.
- Semantic colours (error, warning, success, info) are for status only, never decoration.

## Tokens

Each colour has a `Melange<Name>Color` key and a `Melange<Name>Brush` key.

| Token | Dark | Light | Use |
|---|---|---|---|
| Background | `#151311` | `#FAF8F5` | Window, canvas surround |
| Surface | `#1E1B18` | `#FFFFFF` | Panels, cards |
| SurfaceRaised | `#272320` | `#F3EFEA` | Hover, popups, menus |
| Border | `#3A3430` | `#E2DCD4` | Dividers, control outlines |
| Text | `#EDE8E3` | `#1C1917` | Primary text |
| TextMuted | `#A39A92` | `#6B625A` | Labels, units, hints |
| Accent | `#F2681C` | `#C2410C` | Selection, focus ring, primary button, active tool |
| OnAccent | `#151311` | `#FFFFFF` | Text on the accent |
| Error / Warning / Success / Info | `#F87171` / `#FBBF24` / `#4ADE80` / `#60A5FA` | `#B91C1C` / `#A44A06` / `#157A3A` / `#1D4ED8` | Status only |
| ErrorSubtle | 18 % error | 12 % error | Background of error messages |

The light warning and success colours are darker than the first draft (`#B45309`, `#15803D`)
because those fell just under 4.5:1 on Surface raised.

Type: `MelangeUiFont` (Inter), `MelangeMonoFont` (Cascadia Mono, then JetBrains Mono, then the
platform's monospace); sizes `MelangeFontSizeCaption` 11, `Dense` 12, `Body` 13, `Subheading` 15,
`Heading` 20.

Shape: `MelangeSpacing1`–`4` (4, 8, 12, 16 px), `MelangeListRowHeight` 28,
`MelangeToolbarButtonSize` 32, `MelangeControlCornerRadius` 6, `MelangePanelCornerRadius` 8.

## Decisions

- Fluent plus Melange tokens, not a third-party theme (owner, 2026-12-17).
- Follow the OS light or dark mode by default (owner, 2026-12-17).
