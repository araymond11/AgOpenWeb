# Operator interface redesign

The redesign keeps the existing .NET guidance backend and every advanced feature. It changes
the web client progressively so field work has a small, readable primary workflow while the
complete configuration remains reachable.

## First slice

- Main navigation and live operating controls have visible labels on tablet screens.
- The chrome uses one green operator accent while preserving the established warning and
  guidance colours.
- Aerial imagery can stay visible during normal field work from the **Aerial** button. The
  choice is stored on that tablet. Boundary drawing still forces imagery on temporarily and
  then restores the operator's previous choice.
- The main navigation vocabulary has an initial French translation. Untranslated advanced
  settings continue to fall back to English until their workflow is redesigned.

## Imagery provider boundary

The renderer already supports georeferenced raster backgrounds and live Web-Mercator tiles.
Provider access must remain separate from the renderer:

- Google Maps 2D satellite tiles require a Google Cloud project, billing, a restricted API
  key, per-session requests and visible provider attribution.
- Google's policies restrict prefetching and offline storage, so Google imagery cannot be the
  app's offline field background.
- Field operation must continue to work with no Internet. A saved, licensed field image is the
  offline layer; a configured online provider is an optional live layer.
- No provider key belongs in source control or in an APK resource. Android release builds need
  a secret provisioning path and provider-specific attribution UI.

## Next slices

1. Add a provider-neutral imagery service with explicit `Saved`, `Online satellite`, and
   `Plain` map choices, attribution and connection state.
2. Replace icon-only field and job workflows with named actions and short task screens.
3. Add a persistent operator dock for Field, Boundary, AB line, Marking and More.
4. Translate the task workflows first, then the advanced configuration panels.
5. Validate portrait and landscape layouts on the target Android tablet before removing the
   legacy compact presentation option.
