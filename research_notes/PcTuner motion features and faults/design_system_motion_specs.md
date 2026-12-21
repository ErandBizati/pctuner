# Published motion specifications of major design systems (as of November 2026)

Research date: 2026-11-21. Scope: Material Design 3 (incl. M3 Expressive springs), Microsoft Fluent 2 / WinUI / Windows 11, Apple HIG / SwiftUI, IBM Carbon, Shopify Polaris, Atlassian, Salesforce Lightning, Adobe Spectrum.

Confidence legend used on every finding:
- **[high]** read on the primary source (official doc site, official repo, or official npm package file).
- **[high-proxy]** primary page text, but read through the `r.jina.ai` reader proxy because the official page returns an empty JavaScript shell to a plain fetch. The cited URL is the official page.
- **[medium]** reputable secondary source, or an official but legacy/superseded artifact.
- **[low]** inferred by me, or not verified on any fetched page.

Fetch failures (stated here once, repeated in the relevant Gaps):
- `m3.material.io` pages return only a page title to a direct fetch. Four pages were read through the reader proxy instead; the spring-token table on the M3 specs page rendered as empty placeholders even there, so spring numbers come from the official AndroidX and MDC-Android repositories.
- `polaris-react.shopify.com/tokens/motion` now 301-redirects to `shopify.dev/docs/api/polaris`; the Wayback Machine could not be fetched. Polaris values come from the official `polaris-tokens` source file.
- `spectrum.adobe.com/page/motion/` is now a Spectrum 2 page with no numeric values. Spectrum values come from the official `@spectrum-css` npm packages.
- `lightningdesignsystem.com/kinetics/*` redirects to `v1.lightningdesignsystem.com` (the SLDS 1 archive). No SLDS 2 motion token page was found.
- SwiftUI documentation pages do not print numeric values for the `.smooth` / `.snappy` / `.bouncy` presets.
- The default stagger delay of Fluent UI React's `Stagger` component could not be found.

---

## 1. What duration scale and easing curves do these systems specify (token names and exact values)?

### Takeaway
Every system except Apple publishes a discrete duration ladder that tops out at 400-600 ms for ordinary UI (Material goes to 1000 ms, Spectrum to 3000 ms for special cases) and a small set of cubic-bezier curves split into enter (decelerate), exit (accelerate) and on-screen (ease-in-out / "standard"). Apple publishes no duration scale or bezier tokens at all; it specifies springs by `duration` + `bounce`. Material 3 has since May 2025 moved its primary system to six spring tokens per scheme and calls its easing/duration tokens legacy.

### Cited Findings

#### 1.1 Google Material Design 3

**Legacy easing tokens (still the fallback, still used for transitions)** — all [high], source: [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)

| Token (Android attr) | Value | Stated use |
|---|---|---|
| `motionEasingStandardInterpolator` | cubic-bezier(0.2, 0, 0, 1) | utility animation that begins and ends on screen |
| `motionEasingStandardDecelerateInterpolator` | cubic-bezier(0, 0, 0, 1) | utility animation entering the screen |
| `motionEasingStandardAccelerateInterpolator` | cubic-bezier(0.3, 0, 1, 1) | utility animation exiting the screen |
| `motionEasingEmphasizedInterpolator` | path `M 0,0 C 0.05, 0, 0.133333, 0.06, 0.166666, 0.4 C 0.208333, 0.82, 0.25, 1, 1, 1` (two-segment curve, not a single bezier) | common M3 animation that begins and ends on screen |
| `motionEasingEmphasizedDecelerateInterpolator` | cubic-bezier(0.05, 0.7, 0.1, 1) | common M3 animation entering the screen |
| `motionEasingEmphasizedAccelerateInterpolator` | cubic-bezier(0.3, 0, 0.8, 0.15) | common M3 animation exiting the screen |
| `motionEasingLinearInterpolator` | cubic-bezier(0, 0, 1, 1) | simple, non-stylized motion |

**Legacy duration tokens** — [high], same source: [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)

| Token | ms | Token | ms |
|---|---|---|---|
| `motionDurationShort1` | 50 | `motionDurationLong1` | 450 |
| `motionDurationShort2` | 100 | `motionDurationLong2` | 500 |
| `motionDurationShort3` | 150 | `motionDurationLong3` | 550 |
| `motionDurationShort4` | 200 | `motionDurationLong4` | 600 |
| `motionDurationMedium1` | 250 | `motionDurationExtraLong1` | 700 |
| `motionDurationMedium2` | 300 | `motionDurationExtraLong2` | 800 |
| `motionDurationMedium3` | 350 | `motionDurationExtraLong3` | 900 |
| `motionDurationMedium4` | 400 | `motionDurationExtraLong4` | 1000 |

- The same file's transition-defaults table is internally inconsistent with the token table: it labels `motionDurationLong1` as 300 ms, `motionDurationMedium2` as 250 ms, `motionDurationShort2` as 150 ms, `motionDurationShort1` as 75 ms, and gives "standard" easing as cubic-bezier(0.4, 0.0, 0.2, 1) (the Material 2 FastOutSlowIn curve) — [high] that the inconsistency exists — [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)

**Suggested easing + duration pairs** — [high-proxy] — [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration)

| Easing set | Duration | Transition type |
|---|---|---|
| Emphasized | 500 ms | begins and ends on screen |
| Emphasized decelerate | 400 ms | enters the screen |
| Emphasized accelerate | 200 ms | exits the screen |
| Standard | 300 ms | begins and ends on screen |
| Standard decelerate | 250 ms | enters the screen |
| Standard accelerate | 200 ms | exits the screen |

- Emphasized is recommended for most transitions; Standard is for small utility transitions and is the fallback where the emphasized path curve is not supported (the page names iOS and Web) — [high-proxy] — [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration)
- M3 durations are deliberately a little longer than Material 2's so transitions can settle — [high-proxy] — [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration)

**M3 physics / "M3 Expressive" spring system (current primary system)**

- Status (page dated May 2025): the spring system replaces easing-and-duration; it is the default in Jetpack Compose (21 components), available as tokens in MDC-Android, "compatible" on Web, unavailable in Flutter — [high-proxy] — [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works)
- Token naming: `md.sys.motion.spring.[fast|default|slow].[spatial|effects]`; the scheme (standard or expressive) is chosen at product level, so six tokens per scheme — [high-proxy] — [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works)
- The M3 specs page says the easing, duration and path tokens belong to the legacy system; they remain as a fallback and are still used for transitions — [high-proxy] — [M3: Motion specs](https://m3.material.io/styles/motion/overview/specs)

Spring token values, **Standard scheme** — [high] — [AndroidX StandardMotionTokens.kt](https://raw.githubusercontent.com/androidx/androidx/androidx-main/compose/material3/material3/src/commonMain/kotlin/androidx/compose/material3/tokens/StandardMotionTokens.kt); the same six values appear as `?attr/motionSpring*` in [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)

| Token | Damping ratio | Stiffness |
|---|---|---|
| Fast spatial | 0.9 | 1400 |
| Default spatial | 0.9 | 700 |
| Slow spatial | 0.9 | 300 |
| Fast effects | 1.0 | 3800 |
| Default effects | 1.0 | 1600 |
| Slow effects | 1.0 | 800 |

Spring token values, **Expressive scheme** — [high] — [AndroidX ExpressiveMotionTokens.kt](https://raw.githubusercontent.com/androidx/androidx/androidx-main/compose/material3/material3/src/commonMain/kotlin/androidx/compose/material3/tokens/ExpressiveMotionTokens.kt)

| Token | Damping ratio | Stiffness |
|---|---|---|
| Fast spatial | 0.6 | 800 |
| Default spatial | 0.8 | 380 |
| Slow spatial | 0.8 | 200 |
| Fast effects | 1.0 | 3800 |
| Default effects | 1.0 | 1600 |
| Slow effects | 1.0 | 800 |

Official **web conversion of the springs to bezier + duration** (for use where a real spring is unavailable) — [high-proxy] — [M3: Motion specs](https://m3.material.io/styles/motion/overview/specs)

| Scheme | Token | cubic-bezier | Duration |
|---|---|---|---|
| Expressive | fast spatial | 0.42, 1.67, 0.21, 0.90 | 350 ms |
| Expressive | default spatial | 0.38, 1.21, 0.22, 1.00 | 500 ms |
| Expressive | slow spatial | 0.39, 1.29, 0.35, 0.98 | 650 ms |
| Standard | fast spatial | 0.27, 1.06, 0.18, 1.00 | 350 ms |
| Standard | default spatial | 0.27, 1.06, 0.18, 1.00 | 500 ms |
| Standard | slow spatial | 0.27, 1.06, 0.18, 1.00 | 750 ms |
| Both | fast effects | 0.31, 0.94, 0.34, 1.00 | 150 ms |
| Both | default effects | 0.34, 0.80, 0.34, 1.00 | 200 ms |
| Both | slow effects | 0.34, 0.88, 0.34, 1.00 | 300 ms |

Selection rules:
- Spatial tokens are for position, size, rotation, corner radius (may overshoot); effects tokens are for color and opacity (damping 1, never overshoot) — [high-proxy] — [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works); same rule in [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md) [high]
- Speed is chosen by size/distance: fast for small components (switch, button), default for partial-screen (bottom sheet, nav drawer/rail), slow for full-screen — [high] — [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)
- Expressive is the recommended default scheme and overshoots; Standard is for utilitarian products and has minimal bounce; a product should mostly use one scheme — [high-proxy] — [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works)
- Speed values vary by form factor (wearable/phone/tablet) but the ordering fast < default < slow always holds — [high-proxy] — [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works)

#### 1.2 Microsoft Fluent 2, WinUI, Windows 11

**Fluent 2 web tokens (`@fluentui/tokens`)** — [high]

Durations — [fluentui durations.ts](https://raw.githubusercontent.com/microsoft/fluentui/master/packages/tokens/src/global/durations.ts)

| Token | Value |
|---|---|
| `durationUltraFast` | 50 ms |
| `durationFaster` | 100 ms |
| `durationFast` | 150 ms |
| `durationNormal` | 200 ms |
| `durationGentle` | 250 ms |
| `durationSlow` | 300 ms |
| `durationSlower` | 400 ms |
| `durationUltraSlow` | 500 ms |

Curves — [fluentui curves.ts](https://raw.githubusercontent.com/microsoft/fluentui/master/packages/tokens/src/global/curves.ts)

| Token | Value |
|---|---|
| `curveAccelerateMax` | cubic-bezier(0.9, 0.1, 1, 0.2) |
| `curveAccelerateMid` | cubic-bezier(1, 0, 1, 1) |
| `curveAccelerateMin` | cubic-bezier(0.8, 0, 0.78, 1) |
| `curveDecelerateMax` | cubic-bezier(0.1, 0.9, 0.2, 1) |
| `curveDecelerateMid` | cubic-bezier(0, 0, 0, 1) |
| `curveDecelerateMin` | cubic-bezier(0.33, 0, 0.1, 1) |
| `curveEasyEaseMax` | cubic-bezier(0.8, 0, 0.2, 1) |
| `curveEasyEase` | cubic-bezier(0.33, 0, 0.67, 1) |
| `curveLinear` | cubic-bezier(0, 0, 1, 1) |

- The Fluent 2 design site's motion page gives no numeric durations or bezier values; it describes linear / ease-in / ease-out / ease-in-out qualitatively and reserves linear for constant-rate motion such as rotation — [high] — [Fluent 2: Motion](https://fluent2.microsoft.design/motion)

**WinUI 3 named duration resources** — [high] — [Microsoft Learn: Timing and easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing)

| ThemeResource | Value |
|---|---|
| `ControlNormalAnimationDuration` | 250 ms |
| `ControlFastAnimationDuration` | 167 ms |
| `ControlFasterAnimationDuration` | 83 ms |

**WinUI baseline easings** — [high] — [Microsoft Learn: Timing and easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing)
- "Fast Out, Slow In" = cubic-bezier(0, 0, 0, 1): for objects entering the scene (navigating in or spawning).
- "Slow Out, Fast In" = cubic-bezier(1, 0, 1, 1): for objects exiting the scene.

**Windows 11 animation-properties table** — [high] — [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)

| Purpose | Definition | Ease | Timing | Used for |
|---|---|---|---|---|
| Direct Entrance | Fast-In | cubic-bezier(0, 0, 0, 1) | 167, 250, 333 ms | position, scale, rotation |
| Existing Elements | Point to Point | cubic-bezier(0.55, 0.55, 0, 1) | 167, 250, 333 ms | position, scale, rotation |
| Direct Exit | Fast-Out | cubic-bezier(0, 0, 0, 1) | 167 ms | position, scale, rotation; always combined with a fade out |
| Gentle Exit | Soft-Out | cubic-bezier(1, 0, 1, 1) | 167 ms | position, scale |
| Bare Minimum | Fade in + out | linear | 83 ms | opacity |
| Strong Entrance | Elastic In, 3 keyframes | KF1 cubic-bezier(0.85, 0, 0, 1); KF2 cubic-bezier(0.85, 0, 0.75, 1); KF3 cubic-bezier(0.85, 0, 0, 1) | 167 ms; 167 ms; 333 ms | position, scale |

**WinUI worked examples** — [high] — [Microsoft Learn: Motion in practice](https://learn.microsoft.com/en-us/windows/apps/design/motion/motion-in-practice)
- Page transition forward: outgoing content fades out in 150 ms (accelerate easing); incoming content slides up 150 px in 300 ms (decelerate easing).
- Page transition backward: outgoing slides down 150 px in 150 ms (accelerate); incoming fades in over 300 ms (decelerate).
- Object expand: 300 ms, "Standard" easing. Object contract: 150 ms, accelerate easing.

**Windows spring recommendations (Composition `SpringNaturalMotionAnimation`)** — [high] — [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations) (page updated 2026-11-10)

| Property | Normal spring | Dampened spring | Less-dampened spring |
|---|---|---|---|
| Offset | damping ratio 0.8, period 50 ms | 0.85, 50 ms | 0.65, 60 ms |
| Scale/Size | damping ratio 0.7, period 50 ms | 0.8, 50 ms | 0.6, 60 ms |

- Damping ratio semantics: 0 undamped; between 0 and 1 underdamped (oscillates); 1 critically damped (no oscillation); above 1 overdamped — [high] — [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations)

#### 1.3 Apple HIG and SwiftUI

- The HIG Motion page contains no duration scale, no easing curves and no spring numbers; the only numerics are 30-60 fps for games and avoiding sustained oscillation near 0.2 Hz in visionOS — [high] — [Apple HIG: Motion](https://developer.apple.com/design/human-interface-guidelines/motion) (read via the page's JSON data endpoint)
- `Animation.spring(duration:bounce:blendDuration:)` defaults: `duration = 0.5` s (perceptual duration), `bounce = 0.0` (critically damped), `blendDuration = 0`. Bounce range is -1.0 to 1.0 — [high] — [SwiftUI: spring(duration:bounce:blendDuration:)](https://developer.apple.com/documentation/swiftui/animation/spring(duration:bounce:blendduration:))
- Legacy `Animation.spring(response:dampingFraction:blendDuration:)` defaults: `response = 0.5`, `dampingFraction = 0.825`, `blendDuration = 0` — [high] — [SwiftUI: spring(response:dampingFraction:blendDuration:)](https://developer.apple.com/documentation/swiftui/animation/spring(response:dampingfraction:blendduration:))
- `Animation.interactiveSpring(response:dampingFraction:blendDuration:)` defaults: `response = 0.15`, `dampingFraction = 0.86`, `blendDuration = 0.25`; intended for driving interactive (gesture-following) animation — [high] — [SwiftUI: interactiveSpring(response:dampingFraction:blendDuration:)](https://developer.apple.com/documentation/swiftui/animation/interactivespring(response:dampingfraction:blendduration:))
- Presets `.smooth` (no bounce), `.snappy` (small bounce), `.bouncy` (higher bounce) exist, each with a predefined duration and a tunable `extraBounce`; the docs give no numbers for them — [high] — [SwiftUI: Animation](https://developer.apple.com/documentation/swiftui/animation), [SwiftUI: Spring](https://developer.apple.com/documentation/swiftui/spring)
- Worked conversion in the docs: `Spring(duration: 0.5, bounce: 0.3)` equals mass 1.0, stiffness 157.9, damping 17.6; `Spring(mass: 1, stiffness: 100, damping: 10)` equals duration 0.63, bounce 0.5 — [high] — [SwiftUI: Spring](https://developer.apple.com/documentation/swiftui/spring)
- WWDC23 guidance on bounce: 0 is the general-purpose default; about 0.15 gives a brisker tail with barely visible bounce; about 0.3 is noticeably bouncy; above about 0.4 is likely exaggerated for UI. Pick the duration first for pacing, then bounce for character — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
- Since iOS 17-era SwiftUI, the default `withAnimation` animation is a spring with bounce 0 — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
- Conversion to physics parameters given in the talk: mass = 1; stiffness = (2π / duration)²; for bounce >= 0, damping = (1 - bounce) × 4π / duration — [high for mass and stiffness; medium for the damping expression: the transcript extraction was garbled, and I reconstructed it by checking against Apple's documented example (duration 0.5, bounce 0.3 gives stiffness 157.9, damping 17.6), which it reproduces exactly] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/), [SwiftUI: Spring](https://developer.apple.com/documentation/swiftui/spring)
- The same duration/bounce parameters exist in UIKit (`UIView.animate(duration:bounce:)`) and Core Animation (`CASpringAnimation(perceptualDuration:bounce:)`) — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)

#### 1.4 IBM Carbon

Durations — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)

| Token | Value | Stated use |
|---|---|---|
| `duration-fast-01` | 70 ms | micro-interactions such as button and toggle |
| `duration-fast-02` | 110 ms | micro-interactions such as fade |
| `duration-moderate-01` | 150 ms | micro-interactions, small expansion, short-distance movement |
| `duration-moderate-02` | 240 ms | expansion, system communication, toast |
| `duration-slow-01` | 400 ms | large expansion, important system notifications |
| `duration-slow-02` | 700 ms | background dimming |

Easings (two styles x three roles) — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)

| Role | Productive | Expressive | Rule |
|---|---|---|---|
| Standard | cubic-bezier(0.2, 0, 0.38, 0.9) | cubic-bezier(0.4, 0.14, 0.3, 1) | element visible from start to end (expanding tile, sorting rows) |
| Entrance | cubic-bezier(0, 0, 0.38, 0.9) | cubic-bezier(0, 0, 0.3, 1) | element entering the view |
| Exit | cubic-bezier(0.2, 0, 1, 0.9) | cubic-bezier(0.4, 0.14, 1, 1) | element removed from view (closing modal, toast) |

- Productive = efficient, subtle, for task-focused moments (button states, dropdowns, data tables). Expressive = highly visible, reserved for occasional significant moments (opening a new page, primary action). Productive is markedly faster than expressive — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)
- The page's checklist also asks that micro-interactions sit in a fixed 90-120 ms band and use ease-out on user input — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)

#### 1.5 Shopify Polaris

All values [high] — [polaris-tokens motion.ts](https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts) (CSS custom properties are these names prefixed `--p-`)

- Durations: `motion-duration-0` 0 ms, `-50` 50 ms, `-100` 100 ms, `-150` 150 ms, `-200` 200 ms, `-250` 250 ms, `-300` 300 ms, `-350` 350 ms, `-400` 400 ms, `-450` 450 ms, `-500` 500 ms, `-5000` 5000 ms (the token number is the millisecond value).

| Easing token | Value | Rule in the token's description (paraphrased) |
|---|---|---|
| `motion-ease` | cubic-bezier(0.25, 0.1, 0.25, 1) | quick response, controlled finish; default for any user interaction |
| `motion-ease-in` | cubic-bezier(0.42, 0, 1, 1) | slow start, top-speed finish; use sparingly |
| `motion-ease-out` | cubic-bezier(0.19, 0.91, 0.38, 1) | top-speed start, slow finish; use sparingly |
| `motion-ease-in-out` | cubic-bezier(0.42, 0, 0.58, 1) | symmetric; default for system-triggered transitions |
| `motion-linear` | cubic-bezier(0, 0, 1, 1) | constant speed; continuous mechanical animation such as spinners |

- Keyframe tokens: `motion-keyframes-appear-above` / `-appear-below` translate by one `space-100` step while fading opacity 0 to 1; `motion-keyframes-bounce` scales 1 to 0.85 to 1.05 to 1; `motion-keyframes-pulse` scales 0.85 to 2.5 while fading out; plus `fade-in` and `spin` — [high] — [polaris-tokens motion.ts](https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts)

#### 1.6 Atlassian Design System

**New motion foundation (early access, behind feature flag `platform-dst-motion-uplift`, limited component coverage)** — [high] — [Atlassian: Motion](https://atlassian.design/foundations/motion), [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)

| Token | Value | Stated use |
|---|---|---|
| `motion.duration.instant` | 0 ms | instant feedback (focus state) |
| `motion.duration.xxshort` | 50 ms | high-frequency interaction (list item hover) |
| `motion.duration.xshort` | 100 ms | subtle pressed states, quick exits (popup exit) |
| `motion.duration.short` | 150 ms | interactive emphasis, small entrances (popup enter) |
| `motion.duration.medium` | 200 ms | medium exits (modal exit, flag exit) |
| `motion.duration.long` | 250 ms | medium entrances (modal enter, flag enter) |
| `motion.duration.xlong` | 400 ms | large, page-level transitions |
| `motion.duration.xxlong` | 600 ms | onboarding, full-screen overlays |

| Curve name | Value | Stated use | Source |
|---|---|---|---|
| Ease-out bold | cubic-bezier(0, 0.4, 0, 1) | panel or flag entering | [Atlassian: Motion](https://atlassian.design/foundations/motion) [high] |
| Ease-in-out bold | cubic-bezier(0.4, 0, 0, 1) | scaling modals, repositioning | [Atlassian: Motion](https://atlassian.design/foundations/motion) [high] |
| Ease-in practical | cubic-bezier(0.6, 0, 0.8, 0.6) | exits | [Atlassian: Motion](https://atlassian.design/foundations/motion) [high] |
| Ease-out practical (`motion.easing.out.practical`) | cubic-bezier(0.4, 1, 0.6, 1) | popup entrances, hover background fades | [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion) [high] |

- Token names `motion.easing.out.bold`, `motion.easing.in.practical`, `motion.easing.inout.bold` are listed on the applying-motion page without values; pairing them with the three curves above by name is my mapping — [low for the name-to-value pairing] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- General ranges: interactions (hover, press) 50-150 ms; transitions (enter, exit, move) 150-400 ms; examples: list-item hover 50 ms, dropdown entrance 150 ms, modal entrance 250 ms — [high] — [Atlassian: Motion](https://atlassian.design/foundations/motion)
- Keyframe tokens: `motion.keyframe.fade.in` / `.out` (opacity 0-100 % / 100-0 %); `motion.keyframe.scale.in.small` (95 % to 100 %) and `.scale.out.small` (100 % to 95 %) for modal and spotlight — [high] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- Composite semantic tokens bundle duration + easing + properties, for example `motion.popup.enter.top|bottom|left|right`, `motion.modal.enter` / `.exit`, `motion.flag.enter` / `.exit` / `.reposition`, `motion.blanket.enter` / `.exit`, `motion.spotlight.enter` / `.exit` — [high] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)

**Legacy `@atlaskit/motion` package constants** — [high that these are the package's values; they predate the new foundation] — [durations.js](https://unpkg.com/@atlaskit/motion/dist/esm/utils/durations.js), [curves.js](https://unpkg.com/@atlaskit/motion/dist/esm/utils/curves.js)
- Durations: `none` 0, `small` 100, `medium` 350, `large` 700 (ms); `durationStep` 25.
- Curves: `easeInOut` cubic-bezier(0.15, 1, 0.3, 1); `easeOut` cubic-bezier(0.2, 0, 0, 1); `easeIn` cubic-bezier(0.8, 0, 0, 0.8); `easeIn40Out` cubic-bezier(0.4, 0, 0, 1); `easeIn60Out` cubic-bezier(0.6, 0, 0, 1); `easeIn80Out` cubic-bezier(0.8, 0, 0, 1); `linear` cubic-bezier(0, 0, 1, 1).

#### 1.7 Salesforce Lightning Design System

**Kinetics (SLDS 1 archive; the page describes these as reference values that would become styling hooks later)** — [high that the archived official page states them; medium as a statement of current SLDS 2 practice] — [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/), [SLDS v1: Implementing Kinetics](https://v1.lightningdesignsystem.com/kinetics/implementing-kinetics/)

| Hook | Value | Element size |
|---|---|---|
| `--kx-duration-xshort` | 75 ms | small |
| `--kx-duration-short` | 150 ms | small (example: icons) |
| `--kx-duration-normal` | 250 ms | medium (example: vertical navigation) |
| `--kx-duration-long` | 400 ms | large (example: panels) |
| `--kx-duration-xlong` | 600 ms | large |

| Hook | Value |
|---|---|
| `--kx-ease-none` | cubic-bezier(0, 0, 1, 1) |
| `--kx-ease-in` | cubic-bezier(0.3, 0, 1, 0.3) |
| `--kx-ease-out` | cubic-bezier(0, 0.3, 0.15, 1) |
| `--kx-ease-in-out` | cubic-bezier(0.3, 0, 0.15, 1) |
| `--kx-ease-under` (anticipation) | cubic-bezier(0.7, 0, 0.7, -0.75) |
| `--kx-ease-over` (overshoot) | cubic-bezier(0.3, 1.75, 0.3, 1) |
| `--kx-ease-under-over` | cubic-bezier(0.7, -0.4, 0.4, 1.4) |
| `--kx-ease-ripple` (pattern) | cubic-bezier(0.35, 0.01, 0.62, 0.99) |

- Easing selection rules: ease-out for user-triggered motion, ease-in-out for system-triggered motion; ease-out when moving into view, ease-in when moving out of view, ease-none (linear) for fades and for color/opacity/shadow ("light") changes; `under` exaggerates anticipation, `over` exaggerates the ending — [high for the archived page] — [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/)

**Legacy SLDS design tokens (Time category)** — [high for the archived page] — [SLDS v1: Design tokens](https://v1.lightningdesignsystem.com/design-tokens/)
- `$duration-instantly` 0 s; `$duration-immediately` 0.05 s (3 frames); `$duration-quickly` 0.1 s (6 frames); `$duration-promptly` 0.2 s (12 frames); `$duration-slowly` 0.4 s (24 frames); `$duration-paused` 3.2 s (192 frames). No easing tokens in that category.

#### 1.8 Adobe Spectrum

- The current Spectrum motion page (Spectrum 2) contains no duration or easing values and says Spectrum 2 motion is still being developed — [high] — [Spectrum: Motion](https://spectrum.adobe.com/page/motion/)

Values shipped in Adobe's official CSS token packages — [high that the packages contain them; medium as a statement of design guidance, since the design site no longer prints them] — [@spectrum-css/tokens global-vars.css](https://unpkg.com/@spectrum-css/tokens/dist/css/global-vars.css); identical values under the older `--spectrum-global-animation-*` names in [@spectrum-css/vars spectrum-global.css](https://unpkg.com/@spectrum-css/vars/dist/spectrum-global.css)

| Token | Value | Token | Value |
|---|---|---|---|
| `--spectrum-animation-duration-0` | 0 ms | `--spectrum-animation-duration-700` | 350 ms |
| `--spectrum-animation-duration-100` | 130 ms | `--spectrum-animation-duration-800` | 400 ms |
| `--spectrum-animation-duration-200` | 160 ms | `--spectrum-animation-duration-900` | 450 ms |
| `--spectrum-animation-duration-300` | 190 ms | `--spectrum-animation-duration-1000` | 500 ms |
| `--spectrum-animation-duration-400` | 220 ms | `--spectrum-animation-duration-2000` | 1000 ms |
| `--spectrum-animation-duration-500` | 250 ms | `--spectrum-animation-duration-4000` | 2000 ms |
| `--spectrum-animation-duration-600` | 300 ms | `--spectrum-animation-duration-6000` | 3000 ms |

| Token | Value |
|---|---|
| `--spectrum-animation-ease-in-out` | cubic-bezier(0.45, 0, 0.4, 1) |
| `--spectrum-animation-ease-in` | cubic-bezier(0.5, 0, 1, 1) |
| `--spectrum-animation-ease-out` | cubic-bezier(0, 0, 0.4, 1) |
| `--spectrum-animation-linear` / `--spectrum-animation-ease-linear` | cubic-bezier(0, 0, 1, 1) |

- One alias pairing visible in the older package: loupe entry and loupe exit both use `duration-300` (190 ms), i.e. a symmetric enter/exit — [high] — [@spectrum-css/vars spectrum-global.css](https://unpkg.com/@spectrum-css/vars/dist/spectrum-global.css)

### Inferences
- [low] Cross-system "consensus ladder" visible in the tables: a micro-interaction step at 50-110 ms (Fluent 50/100, Material 50/100, Carbon 70/110, Atlassian 50/100, Polaris 50/100, SLDS 75, WinUI 83, Spectrum 130); a small-transition step at 150-200 ms; a medium step at 240-300 ms; a large step at 400-500 ms; anything above 600 ms is reserved for full-screen or background dimming.
- [low] WinUI's 83 / 167 / 250 / 333 ms values are 5 / 10 / 15 / 20 frames at 60 Hz, which is why they do not land on round numbers; the web systems round to 50 ms steps instead. For a WPF app, either ladder is workable; the WinUI one matches the host OS.
- [low] Three systems publish essentially the same "decelerate into rest" enter curve family: WinUI and Fluent `curveDecelerateMid` and Material standard-decelerate are all exactly cubic-bezier(0, 0, 0, 1); Carbon entrance-expressive (0, 0, 0.3, 1) and Spectrum ease-out (0, 0, 0.4, 1) are softer variants of the same shape.
- [low] Mapping between spring vocabularies, derived from Apple's published formula (mass 1, stiffness = (2π/duration)², damping = (1 - bounce) × 4π/duration): the damping ratio equals 1 - bounce for bounce >= 0, and perceptual duration = 2π / sqrt(stiffness) when mass is 1. Applying this to Material's tokens (assuming unit mass, which I did not verify in the Compose source): standard default spatial (0.9, 700) is roughly bounce 0.1, duration 0.24 s; standard fast spatial (0.9, 1400) roughly 0.17 s; standard slow spatial (0.9, 300) roughly 0.36 s; expressive default spatial (0.8, 380) roughly bounce 0.2, 0.32 s; expressive fast spatial (0.6, 800) roughly bounce 0.4, 0.22 s; expressive slow spatial (0.8, 200) roughly 0.44 s; effects springs (damping 1.0; 3800 / 1600 / 800) roughly 0.10 / 0.16 / 0.22 s. SwiftUI's legacy default dampingFraction 0.825 corresponds to bounce 0.175.
- [low] Material's own web conversions (350 / 500 / 650-750 ms) are much longer than those perceptual durations because they approximate time-to-settle, not the spring period. A team converting springs to fixed durations should expect the fixed duration to be roughly 2x the "perceptual" one.
- [low, not researched here] WPF implementation note: these bezier values map onto `KeySpline` in spline key frames, but `KeySpline` control points are limited to the 0-1 range, so overshoot curves (Material expressive web conversions with y above 1, SLDS `ease-over`) need a custom easing function or a real spring integrator instead. This is from general knowledge, not from a source fetched in this research; verify before relying on it.

### Gaps
- Material: the per-form-factor spring values (wearable / tablet) are mentioned but the table rendered as placeholders through the proxy; only the AndroidX phone-default values were verified. The `md.sys.motion.easing.*` / `md.sys.motion.duration.*` token spellings were not read on m3.material.io (direct fetch returns an empty shell); the Android attribute names above are the verified equivalents.
- Fluent 2: no published rule was found mapping each curve token (`curveDecelerateMax` vs `Mid` vs `Min`, etc.) or each duration token to a use case; the design site is qualitative only.
- Apple: numeric duration/bounce of `.smooth`, `.snappy`, `.bouncy` are not printed on the documentation pages fetched. The default durations of `easeIn` / `easeOut` / `easeInOut` are likewise not stated there.
- Polaris: the documentation site page for motion tokens could not be read (redirect to shopify.dev; archive blocked). No usage rules for the duration tokens were found in the source file (only the easings carry descriptions).
- Atlassian: exact bezier values are not printed next to the token names `motion.easing.out.bold`, `in.practical`, `inout.bold`.
- Salesforce: no SLDS 2 motion-token page was found; everything above is from the SLDS 1 archive.
- Spectrum: the Spectrum 1 guidance that mapped each duration step to a use case could not be reached; only raw token values were verified.

---

## 2. Enter versus exit asymmetry, staggering/choreography, and distance-dependent duration

### Takeaway
Material, WinUI, Atlassian and Carbon all make exits faster than entrances (ratios between 0.4x and 0.8x) and all pair decelerating curves with entrances and accelerating curves with exits. Only Carbon publishes a hard stagger number (20 ms per item, 500 ms cap for the whole sequence); only WinUI publishes a travel distance (150 px page slide). Every system says duration should grow with size or distance, but none publishes a formula.

### Cited Findings

**Enter vs exit**
- Material 3: exit, dismiss and collapse transitions are shorter than enter or persistent ones; recommended pairs are 400 ms emphasized-decelerate in versus 200 ms emphasized-accelerate out (2:1), or 250 ms in versus 200 ms out for the standard set — [high-proxy] — [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration)
- Material 3: a permanent exit accelerates (ends at peak velocity, implying it cannot be retrieved); a temporary exit, such as a drawer that can be pulled back, uses the on-screen "emphasized" curve and comes to rest just off screen — [high-proxy] — [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration)
- Carbon makes the same permanent-versus-recallable distinction: exit easing for elements leaving for good, standard easing for an element that leaves but stays nearby (side panel) — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)
- WinUI: outgoing content 150 ms with accelerate easing, incoming content 300 ms with decelerate easing (exit = 0.5x enter); expand 300 ms versus contract 150 ms — [high] — [Microsoft Learn: Motion in practice](https://learn.microsoft.com/en-us/windows/apps/design/motion/motion-in-practice)
- Windows 11: entrances may take 167, 250 or 333 ms; both exit types are fixed at 167 ms; a direct exit must always be combined with a fade out — [high] — [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)
- WinUI back navigation is quicker and more direct than forward navigation because users expect to return to the prior state as fast as possible — [high] — [Microsoft Learn: Directionality and gravity](https://learn.microsoft.com/en-us/windows/apps/design/motion/directionality-and-gravity)
- WinUI: showing the outgoing scene leave buys time to prepare incoming content and improves perceived performance — [high] — [Microsoft Learn: Directionality and gravity](https://learn.microsoft.com/en-us/windows/apps/design/motion/directionality-and-gravity)
- Atlassian: exits should be faster than entrances so dismissed elements do not block the workflow; exit duration is 50 ms or 100 ms shorter than the matching entrance; entering uses ease-out, exiting ease-in, in-place repositioning/scaling ease-in-out — [high] — [Atlassian: Motion](https://atlassian.design/foundations/motion), [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- Atlassian component pairs: popup/dropdown enter 150 ms (ease-out bold) and exit 100 ms (ease-in practical); flag enter 250 ms (ease-out bold) and exit 200 ms (ease-in practical); modal enter 250 ms (ease-in-out bold) and exit 200 ms (ease-in practical) — [high for the flag example and the duration-token use notes; medium for the dropdown and modal rows, because the page's table columns appeared swapped in the fetched rendering and I resolved them using the duration-token descriptions] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- Atlassian: elements should open from and exit toward their trigger or entry direction; scale changes are small (95 % to 100 %) — [high] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- Apple: a view should be dismissed consistently with how it was revealed (something that slid in from the top should not leave sideways) — [high] — [Apple HIG: Motion](https://developer.apple.com/design/human-interface-guidelines/motion)
- Salesforce Kinetics: ease-out into view, ease-in out of view, linear for fades; CSS transitions suit symmetric state changes and keyframe animations suit asymmetric ones — [high for the archived page] — [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/), [SLDS v1: Implementing Kinetics](https://v1.lightningdesignsystem.com/kinetics/implementing-kinetics/)
- Spectrum (legacy alias): loupe entry and exit share the same 190 ms duration — [high] — [@spectrum-css/vars spectrum-global.css](https://unpkg.com/@spectrum-css/vars/dist/spectrum-global.css)

**Staggering and choreography**
- Carbon: 20 ms between staggered table items; keep the whole stagger within 500 ms and adjust the per-item delay to the item count — [high] — [Carbon: Choreography](https://carbondesignsystem.com/elements/motion/choreography/)
- Carbon entrance order: (1) static shell and navigation, (2) static body content, (3) dynamic content such as table data, (4) primary action, (5) animated content such as data visualizations; stable content first, most important last — [high] — [Carbon: Choreography](https://carbondesignsystem.com/elements/motion/choreography/)
- Carbon: motion follows the grid and never travels diagonally; reversing the entrance motion signals cancellation — [high] — [Carbon: Choreography](https://carbondesignsystem.com/elements/motion/choreography/)
- Fluent 2: staggering softens the entry of large sets and directs the eye; use short offsets and watch total duration; offsets for repeated content may start larger and shrink; prefer stagger, but drop it for very large groups where it would take too long; important elements get more prominent, longer motion while minor ones are grouped and synchronized — [high] — [Fluent 2: Motion](https://fluent2.microsoft.design/motion)
- Material 3: fully fade out old content before fading in new content; if a cross-fade is unavoidable keep it short and hide it in the fastest part of the transition; move grouped elements along one primary axis; do not use bouncy springs for common transitions; top-level destination changes use a quick fade — [high-proxy] — [M3: Applying transitions](https://m3.material.io/styles/motion/transitions/applying-transitions)
- Material 3: use skeleton loaders with a subtle pulse so layout stays stable; avoid jump cuts by default, though they can be acceptable where efficiency dominates (opening a menu in a productivity app) — [high-proxy] — [M3: Applying transitions](https://m3.material.io/styles/motion/transitions/applying-transitions)
- Atlassian: avoid several simultaneous animations competing for attention; use one or two properties per transition; no stagger value is given — [high] — [Atlassian: Motion](https://atlassian.design/foundations/motion), [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- Apple (WWDC23): with springs, different properties may settle at different times and this is treated as natural, not something to correct — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)

**Distance- and size-dependent duration**
- Material: duration should increase with the area or distance covered; examples 200 ms for small-area and 500 ms for large-area transitions; spring speed tokens encode the same rule (fast / default / slow by component size) — [high / high-proxy] — [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md), [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration)
- Carbon: the larger the change in distance or size, the longer the animation; Carbon uses a non-linear duration scale for perceptual consistency and points to a Motion Generator tool; dynamic duration is described as upcoming — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)
- Fluent 2: base duration on element size and distance traveled; larger elements get more time; no scale given — [high] — [Fluent 2: Motion](https://fluent2.microsoft.design/motion)
- Atlassian: larger elements generally get longer durations; anything triggered dozens of times a day should stay under 150 ms — [high] — [Atlassian: Motion](https://atlassian.design/foundations/motion)
- Salesforce Kinetics: small elements use xshort/short (75/150 ms), medium use normal (250 ms), large use long/xlong (400/600 ms) — [high for the archived page] — [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/)
- Travel distances actually published: WinUI page transition 150 px slide — [high] — [Microsoft Learn: Motion in practice](https://learn.microsoft.com/en-us/windows/apps/design/motion/motion-in-practice); Polaris appear-above/below keyframes translate by one `space-100` spacing step — [high] — [polaris-tokens motion.ts](https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts); Atlassian scale-in from 95 % — [high] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)

### Inferences
- [low] Exit-to-enter duration ratios actually published: Material emphasized 0.5 (200/400), Material standard 0.8 (200/250), WinUI 0.5 (150/300), Windows 11 0.5-1.0 (167 versus 167-333), Atlassian 0.67-0.8 (100/150, 200/250). A token rule of "exit = enter minus one ladder step, never slower than enter" satisfies all of them.
- [low] For a data dashboard, Carbon's choreography is the most directly applicable published rule set: shell first, static text next, data rows staggered at about 20 ms with a 500 ms cap, charts last. With a 500 ms cap and 20 ms steps that implies at most about 25 staggered items before the per-item delay must shrink.
- [low] Because no system publishes a distance formula, the practical pattern is three size classes (small / medium / large) mapped to three duration tokens, which is exactly what Material's fast/default/slow springs and Salesforce's short/normal/long hooks do.

### Gaps
- No system examined publishes a formula for duration as a function of pixels traveled. Carbon references a generator tool; its algorithm was not fetched.
- The default per-item delay of Fluent UI React's `Stagger` component could not be found.
- Material 3 shared-axis slide distances and fade-through timings were not present on the transitions page as rendered; they are not recorded here.
- No stagger interval was found for Material 3, Apple, Atlassian, Polaris, Salesforce or Spectrum.

---

## 3. Spring animation versus fixed-duration easing: when each is recommended and why springs handle interruption better

### Takeaway
Apple and Google now treat springs as the default for anything that moves and keep fixed easing for the cases where no interruption or gesture is involved; Microsoft treats springs as an optional, playful accent and keeps cubic-bezier as the baseline. The shared technical argument is velocity continuity: a spring can start from any velocity, so a retargeted or gesture-released animation does not jump, whereas a timing curve always restarts from zero velocity.

### Cited Findings
- Apple (WWDC23): an ease-in-out curve is continuous only when starting from rest; it cannot accept an initial velocity, so handing off from a gesture produces an abrupt change. A spring stays continuous in both position and velocity whether starting from rest or mid-motion — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
- Apple (WWDC23): when a spring is retargeted mid-flight it uses its current velocity as the starting velocity toward the new target; SwiftUI carries gesture velocity into the spring automatically — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
- Apple (SwiftUI docs): a `spring` animation replaces a prior spring on the same property while preserving velocity from one to the next — [high] — [SwiftUI: Animation](https://developer.apple.com/documentation/swiftui/animation)
- Apple (WWDC23): linear timing has velocity jumps at both ends; reserve it for things like a repeating spinner, not for movement — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
- Apple (WWDC23): a spring never mathematically stops; "settling duration" is unpredictable and differs from the perceptual `duration` parameter; do not gate user-facing changes on settling; completion callbacks are based on perceptual duration — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
- Apple (WWDC18): start at 100 % damping (no overshoot) and add bounce only for a reason, chiefly when the triggering gesture carries momentum; example: tap to expand uses 100 % damping, swipe to dismiss about 80 % — [high] — [WWDC18: Designing Fluid Interfaces](https://developer.apple.com/videos/play/wwdc2018/803/)
- Apple (WWDC18): the speakers avoid describing springs by duration because a spring is always ready to be redirected; interfaces should accept redirection at any point, and timed animations take control away from the user until they finish — [high] — [WWDC18: Designing Fluid Interfaces](https://developer.apple.com/videos/play/wwdc2018/803/)
- Apple HIG: people should be able to cancel motion and should not have to wait for an animation to finish before acting, especially a repeated one — [high] — [Apple HIG: Motion](https://developer.apple.com/design/human-interface-guidelines/motion)
- Material 3: springs are intended to handle gestures, interruptions and retargeting; on the web, use real springs when possible and use the bezier conversions only for animations with no interruption or gesture — [high-proxy] — [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works), [M3: Motion specs](https://m3.material.io/styles/motion/overview/specs)
- Material 3: properties that must not overshoot (color, opacity) use critically damped "effects" springs (damping 1) instead of a timing curve — [high] — [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)
- Material 3 nevertheless advises against overtly bouncy springs for common navigation transitions — [high-proxy] — [M3: Applying transitions](https://m3.material.io/styles/motion/transitions/applying-transitions)
- Microsoft: springs are presented as a way to make motion livelier and draw attention compared with a cubic bezier, with visible or subtle oscillation depending on brand; recommended damping ratios 0.6-0.85 with a 50-60 ms period — [high] — [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations)
- Microsoft: a spring can be driven by input through `InteractionTracker` inertia modifiers so the motion adapts to how hard or fast the user swipes; `InitialVelocity` is a settable property — [high] — [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations)
- Windows 11's standard property table is entirely cubic-bezier plus fixed durations; its one "elastic" entrance is built from three bezier keyframes, not a spring — [high] — [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)
- Salesforce Kinetics approximates overshoot and anticipation with out-of-range bezier curves (`ease-over`, `ease-under`) instead of springs — [high for the archived page] — [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/)
- Carbon, Polaris, Atlassian (new foundation) and Spectrum tokens are duration + bezier only; no spring tokens appear in the sources read — [high that none appear in the fetched sources] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/), [polaris-tokens motion.ts](https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts), [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion), [@spectrum-css/tokens global-vars.css](https://unpkg.com/@spectrum-css/tokens/dist/css/global-vars.css)

### Inferences
- [low] Decision rule consistent with all three vendors that publish springs: use a spring for spatial properties (position, size, scale) on anything the user can interrupt, reverse or drive by gesture (panel expand/collapse, hover-driven scale, drag); use fixed duration + bezier (or a critically damped spring) for opacity and color, and for one-shot system transitions that cannot be interrupted.
- [low] For a dense desktop dashboard the conservative choice all sources support is low or zero bounce: Apple's default is bounce 0, Material's "standard" scheme is damping 0.9 and is explicitly aimed at utilitarian products, and Microsoft's "dampened" spring is 0.8-0.85. Bounce at or above roughly 0.3-0.4 (damping 0.6-0.7) is positioned by every source as an expressive accent.
- [low] A team that cannot implement true springs in WPF can use Material's published bezier + duration conversions for the standard scheme (cubic-bezier(0.27, 1.06, 0.18, 1.00) at 350 / 500 / 750 ms), accepting Material's own caveat that this loses interruption handling.

### Gaps
- No source read gives a quantitative comparison (for example user-testing data) of springs versus easing.
- Compose's exact retargeting behaviour was not read from Android developer documentation; the Material site only states the intent.
- Whether Fluent UI or WinUI plans a spring token set is not stated in any page fetched.

---

## 4. Reduced-motion rules (what to replace motion with)

### Takeaway
Apple and Material give substitution rules (replace slides, zooms and depth changes with fades; tighten springs; drop decorative effects). Atlassian and Fluent UI React effectively go to instant (0 or 1 ms). Carbon, Fluent 2 design guidance and Lightning stay at the principle level: always provide a static equivalent and avoid flashing.

### Cited Findings
- Apple: when Reduce Motion is on, reduce automatic and repetitive animation including zooming, scaling and peripheral motion; tighten springs to reduce bounce; track animations directly to gestures; avoid animating depth (z-axis) changes; replace x/y/z transitions with fades; avoid animating into and out of blurs — [high] — [Apple HIG: Accessibility](https://developer.apple.com/design/human-interface-guidelines/accessibility)
- Apple: do not make motion the only carrier of important information; supplement with haptics and audio; system components adjust their motion automatically for accessibility settings — [high] — [Apple HIG: Motion](https://developer.apple.com/design/human-interface-guidelines/motion)
- Material 3: with reduced motion on, use subtle fades in place of strong sliding or scaling, and disable decorative effects such as parallax or shape morphing — [high-proxy] — [M3: Applying transitions](https://m3.material.io/styles/motion/transitions/applying-transitions)
- Atlassian: when reduced motion is active, motion is off and state changes are instant; also avoid flashing, rapid oscillation or sweeps across large screen areas, and verify the UI is fully usable with all motion disabled — [high] — [Atlassian: Motion](https://atlassian.design/foundations/motion)
- Atlassian: move focus and fire screen-reader announcements at the start of an animation, not after it ends; never gate errors, confirmations or focus indicators behind a slow entrance — [high] — [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
- Fluent 2 (design guidance): offer a no-motion setting in line with WCAG; keep durations short; avoid flashes and jarring movement; confine motion to the focused element; use ARIA live regions to convey what animation would otherwise communicate — [high] — [Fluent 2: Motion](https://fluent2.microsoft.design/motion)
- Fluent UI React v9 (implementation): by default a motion's reduced-motion variant is the same animation with a 1 ms duration; a `reducedMotion` option lets a motion supply alternative keyframes or parameters instead — [medium: from search-result summaries of the project's pull requests and package diffs, not read in the source file] — [fluentui PR 33353 (mirror)](https://zzxbaibai.2077825672.workers.dev/microsoft/fluentui/pull/33353), [@fluentui/react-motion 9.6.7 diff](https://socket.dev/npm/package/@fluentui/react-motion/diff/9.6.7)
- Windows: `UISettings.AnimationsEnabled` reports whether the user has UI animations enabled; the reference page gives no guidance beyond the boolean — [high] — [Microsoft Learn: UISettings.AnimationsEnabled](https://learn.microsoft.com/en-us/uwp/api/windows.ui.viewmanagement.uisettings.animationsenabled)
- Windows 11: the minimum animation the platform defines is an 83 ms linear opacity fade in and out ("Bare Minimum") — [high] — [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)
- Microsoft's own motion documentation shows still images by default and animates only on click, for accessibility and readability — [high] — [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)
- Carbon: always provide an alternative for state transitions and make sure the same message can be communicated statically; consider reduced motion on smaller devices — [high] — [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)
- Spectrum 2: motion over large surface areas must honor browser and system reduced-motion settings — [high] — [Spectrum: Motion](https://spectrum.adobe.com/page/motion/)
- Salesforce Kinetics: motion can trigger headaches, nausea or vertigo for people with vestibular disorders; avoid blinking, repeated pulsing, scroll-jacking, parallax and movement across large perceived distances — [high for the archived pages] — [SLDS v1: Kinetics overview](https://v1.lightningdesignsystem.com/kinetics/overview/), [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/)

### Inferences
- [low] A reduced-motion token set consistent with the two systems that specify substitutions (Apple, Material): spatial motion (translate, scale, z-depth) becomes an opacity cross-fade; springs become critically damped (bounce 0 / damping 1); decorative or looping motion (parallax, pulsing, morphing) is removed; stagger is removed. The Windows 11 "Bare Minimum" 83 ms linear fade is a ready-made value for the fade.
- [low] Atlassian's "instant" and Fluent UI React's "1 ms" defaults are the stricter interpretation; a dashboard could treat "fade only" as the reduced level and "instant" as what happens when the OS animation setting is off entirely (the Windows setting is a boolean, not a "reduce" preference).
- [low] Data-refresh indicators and loading states still need a non-motion signal under reduced motion (Apple: do not rely on motion alone; Carbon: communicate statically; Fluent: live regions), for example a text or icon state change.

### Gaps
- No Polaris reduced-motion rule was found in the token source, and the docs page could not be fetched.
- The Lightning "Accessible Kinetics" page was not fetched; `prefers-reduced-motion` handling for SLDS is therefore not recorded.
- No Microsoft page read states what a Windows desktop app should substitute when system animations are disabled; the WPF-specific setting (for example `SystemParameters.ClientAreaAnimation`) was not researched here.
- Carbon's component-level `prefers-reduced-motion` behaviour was not verified in source.
- Fluent UI React's 1 ms reduced-motion default was not confirmed in the source file itself.

---

## 5. Where the systems disagree with each other

### Takeaway
The systems agree on direction of easing (decelerate in, accelerate out) and on "exits no slower than entrances", but disagree on how long the ladder runs, on whether springs or curves are the baseline, on how aggressive the curves should be, on what easing a fade should use, and on what reduced motion means. Microsoft's own pages also disagree with each other about exit easing.

### Cited Findings
1. **Spring-first versus curve-first.** Apple makes a bounce-0 spring the default animation and Material calls its easing/duration tokens legacy; Windows 11's standard table is all cubic-bezier and Microsoft frames springs as an optional lively effect; Carbon, Polaris, Atlassian, Spectrum and Lightning publish no spring tokens — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/); [M3: Motion specs](https://m3.material.io/styles/motion/overview/specs) [high-proxy]; [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion); [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations)
2. **Default amount of bounce.** Apple: default bounce 0, add bounce only for a reason (WWDC18: start at 100 % damping). Material: recommends the expressive scheme (damping 0.6-0.8, overshoots) as the default for most products, with standard (0.9) for utilitarian ones. Microsoft: its "normal" spring is 0.7-0.8 damping — [high / high-proxy] — [WWDC18: Designing Fluid Interfaces](https://developer.apple.com/videos/play/wwdc2018/803/); [M3: Motion, how it works](https://m3.material.io/styles/motion/overview/how-it-works); [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations)
3. **How to parameterize a spring.** Apple: perceptual duration + bounce (and explicitly calls mass/stiffness/damping unintuitive). Material: stiffness + damping ratio. Microsoft: damping ratio + period. The three are convertible but not interchangeable as written — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/); [AndroidX StandardMotionTokens.kt](https://raw.githubusercontent.com/androidx/androidx/androidx-main/compose/material3/material3/src/commonMain/kotlin/androidx/compose/material3/tokens/StandardMotionTokens.kt); [Microsoft Learn: Spring animations](https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations)
4. **Length of the "normal" transition.** Material suggests 400-500 ms for an ordinary emphasized enter or on-screen change; Windows 11 caps entrances at 333 ms and WinUI's normal control duration is 250 ms; Atlassian's medium entrance is 250 ms; Carbon's ordinary expansion is 240 ms; Fluent's `durationNormal` is 200 ms — [high / high-proxy] — [M3: Applying easing and duration](https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration); [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion); [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion); [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/); [fluentui durations.ts](https://raw.githubusercontent.com/microsoft/fluentui/master/packages/tokens/src/global/durations.ts)
5. **Top of the scale.** Material goes to 1000 ms; Carbon 700 ms (background dimming only); Atlassian and Lightning 600 ms; Fluent 500 ms; Polaris 500 ms plus a 5000 ms outlier; Spectrum 500 ms plus 1000 / 2000 / 3000 ms; Windows 11 333 ms — [high] — sources as in section 1
6. **Micro-interaction floor.** Fluent, Material, Atlassian and Polaris start at 50 ms; Carbon at 70 ms; Lightning at 75 ms; WinUI at 83 ms; Spectrum's first non-zero step is 130 ms — [high] — sources as in section 1
7. **Exit easing inside Microsoft's own guidance.** The timing-and-easing page says exits use the accelerate curve cubic-bezier(1, 0, 1, 1); the Windows 11 table gives "Direct Exit" the decelerate curve cubic-bezier(0, 0, 0, 1) (with a mandatory fade) and reserves (1, 0, 1, 1) for "Gentle Exit" — [high that both pages say this] — [Microsoft Learn: Timing and easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing); [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion)
8. **Windows versus Fluent web numbers.** WinUI uses frame-derived 83 / 167 / 250 (/333) ms; Fluent 2 web tokens use 50 / 100 / 150 / 200 / 250 / 300 / 400 / 500 ms. Same design language, different ladders — [high] — [Microsoft Learn: Timing and easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing); [fluentui durations.ts](https://raw.githubusercontent.com/microsoft/fluentui/master/packages/tokens/src/global/durations.ts)
9. **How strong the ease-in/ease-out defaults are, and whether to use them at all.** Polaris tells teams to use its dedicated ease-in and ease-out curves sparingly and defaults to the CSS-standard `ease` shape for interactions; Material, WinUI, Carbon and Atlassian make decelerate-in / accelerate-out the primary rule — [high] — [polaris-tokens motion.ts](https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts); [Microsoft Learn: Timing and easing](https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing); [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/); [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)
10. **Easing for fades and color.** Lightning says opacity, color and shadow changes get no easing (linear); Windows 11's minimum fade is linear; MDC-Android's `MaterialFade` uses linear; but Material's spring system animates color and opacity with a critically damped spring (non-linear), and Atlassian uses an ease-out curve for hover background fades — [high] — [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/); [Microsoft Learn: Motion in Windows 11](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion); [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md); [Atlassian: Motion](https://atlassian.design/foundations/motion)
11. **Selection axis for easing.** Polaris and Lightning choose easing by who triggered the motion (user versus system); Material, WinUI, Carbon and Atlassian choose by direction relative to the viewport (entering, exiting, staying); Carbon adds a second axis (productive versus expressive) — [high] — [polaris-tokens motion.ts](https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts); [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/); [Carbon: Motion overview](https://carbondesignsystem.com/elements/motion/overview/)
12. **Linear timing.** Apple says avoid linear for movement (spinner only); Fluent 2 and Polaris likewise restrict it to constant-rate motion; Lightning actively prescribes linear for all fades — [high] — [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/); [Fluent 2: Motion](https://fluent2.microsoft.design/motion); [SLDS v1: Kinetics, making things move](https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/)
13. **Cross-fading.** Material says avoid cross-fades (fade out fully, then fade in); Apple's reduced-motion advice is to replace transitions with fades; WinUI's page transition overlaps a fade-out with a slide-in — [high-proxy / high] — [M3: Applying transitions](https://m3.material.io/styles/motion/transitions/applying-transitions); [Apple HIG: Accessibility](https://developer.apple.com/design/human-interface-guidelines/accessibility); [Microsoft Learn: Motion in practice](https://learn.microsoft.com/en-us/windows/apps/design/motion/motion-in-practice)
14. **Diagonal motion.** Carbon forbids diagonal movement (motion follows the grid); Spectrum 2 assigns diagonal motion a meaning (a context switch) and permits it sparingly — [high] — [Carbon: Choreography](https://carbondesignsystem.com/elements/motion/choreography/); [Spectrum: Motion](https://spectrum.adobe.com/page/motion/)
15. **Reduced motion.** Apple and Material substitute fades and tighter springs; Atlassian goes instant; Fluent UI React defaults to 1 ms — [high / medium] — sources as in section 4
16. **Should durations be used to describe motion at all.** Apple's fluid-interfaces guidance avoids "duration" for springs and warns settling time is unpredictable; Carbon, Atlassian, Fluent and Polaris define motion primarily by duration tokens — [high] — [WWDC18: Designing Fluid Interfaces](https://developer.apple.com/videos/play/wwdc2018/803/); [WWDC23: Animate with springs](https://developer.apple.com/videos/play/wwdc2023/10158/)
17. **Internal inconsistency in Material's Android doc.** The same file lists `motionDurationLong1` as 450 ms in the token table and 300 ms in the transition-defaults table, and uses the M2 curve (0.4, 0, 0.2, 1) under the name "standard" where the M3 token is (0.2, 0, 0, 1) — [high] — [MDC-Android Motion.md](https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md)
18. **Atlassian old versus new.** Legacy `@atlaskit/motion` durations are 100 / 350 / 700 ms; the new foundation tops ordinary transitions at 250 ms with 400 / 600 ms reserved for page-level and full-screen cases, a marked speed-up — [high] — [durations.js](https://unpkg.com/@atlaskit/motion/dist/esm/utils/durations.js); [Atlassian: Applying motion](https://atlassian.design/foundations/motion/applying-motion)

### Inferences
- [low] The direction of travel over time is toward shorter, more utilitarian timing for productivity software (Atlassian's rework, Carbon's "productive" style, Windows 11's 167-333 ms band) and toward springs for consumer and touch-first platforms (Apple, Material Expressive). A dark-themed desktop data dashboard sits in the first camp; Windows 11's table plus Carbon's productive curves and choreography are the closest published fits, with Material's standard-scheme springs as the reference if springs are wanted.
- [low] Where Microsoft's pages conflict on exit easing, the Windows 11 page is the more recent, more specific one (it is tagged for Windows 11 and distinguishes two exit types); the conflict is best resolved by using decelerate + fade for fast dismissals and the accelerate curve for softer exits, which is literally what that table says.
- [low] The fade-easing disagreement matters little in practice at 83-150 ms; it becomes visible only on longer fades (200 ms and up), which is where Material's critically damped "effects" springs sit.

### Gaps
- The disagreements above are limited to what was readable; Polaris and Spectrum design-site prose and SLDS 2 guidance were not available, so their positions may be understated.
- No source read gives the vendors' reasons for differing scale tops (for example why Material allows 1000 ms) beyond Material's remark that M3 durations were lengthened so transitions can settle.
- I found no reliable primary statement of current Spectrum 2 or SLDS 2 motion token values; both systems appear to be mid-revision on motion as of this research.
