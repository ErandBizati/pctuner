# Motion design reference

This is PcTuner's standing reference for motion: the rules the evidence supports for a dashboard that updates once a second, the published values those rules are built from, and how the app's code and the six motion drafts that were built compare, and what was chosen. Use "Principles" to decide whether something should move, "Reference values" to pick numbers, and "Element by element" before changing a control. Add to it when new evidence or measurements arrive, keeping the source link and confidence tag on every claim.

## What was decided

On 2026-11-21, after the six drafts below had been compared, **Research became the default** and **Still was kept** as the low-motion alternative. Instrument, Windows, Spring and Lively were removed from the code. Their values, sources and hypotheses stay in "The six drafts" and "Traceability of each value", and a contact sheet of each is in `docs/motion/styles/`, so any of them can be rebuilt from this page. A saved setting naming a removed draft falls back to Research.

The sections below describe the code as it stood when the drafts were compared. Where the code has changed since, a line beginning "Since changed" says how. Changes made with the decision:

| Change | Where | What it settles |
|---|---|---|
| Heartbeat shortened from 700 ms to `Base` (250 ms in Research, 100 ms in Still); a test now fails if any style's `Pulse` exceeds its `Base` | `MotionProfile.cs` | The 70% duty cycle. The mildest of the three options (shorten, play only after a gap, drop); the other two are still open |
| Process-row bars drawn against a stepped scale (2, 5, 10, 25, 50, 100%) that rises at once and falls only after a smaller step, with 25% to spare, has been enough for 30 samples | `BarScale.cs` | Rescaling every sample. A fixed 0 to 100 scale was rejected because per-process CPU is a share of all threads and most bars would be under a pixel. The step values, the 30 samples and the 25% are this project's choices, not from a source |
| Colour blends (severity, hover, focus) take `Fast`, not `Base`: 167 ms in Research, 83 ms in Still | `Controls/Tint.cs` | Severity blend outside the specification's 83 to 167 ms. Hover is now at the top of the published 50 to 150 ms band, not inside it |
| A spring rests at a quarter of a pixel for positions and 1/256 for opacity, whatever the distance travelled, and when slower than that distance per 60 Hz frame. Other properties keep a thousandth of the journey | `Springs.cs` | Rest thresholds tied to the smallest visible change, as Android does. The two constants are this project's choices |
| A newcomer waits `Base`, not `Fast`, when others must make room, and does not wait at all in a style without travel | `Controls/AnimatedStack.cs` | The overlapping stages. Under Research's symmetric curve a card was still a fifth short of its place at `Fast`, and a capture showed the newcomer fading in beneath it. A staged entrance now ends about 500 ms after the sample (250 + 250) |

Measured after the change, with motion always on and no game running: Research 0.52% CPU and 1.6% of a GPU engine, and Still 0.22% and 0.5%, against 1.07% and 4.2% for Instrument before it (one 60-second run each). Nothing was measured with the window focused or under a game.

Left as they were, with the reason:

- **Sparkline step.** Still an eased step once a second. "Sparklines" below calls this an open question to settle by looking.
- **Dwell before a reorder.** A measurement question; see "Open questions".
- **Per-thread bars on a spring.** They stay on a 250 ms timed curve. Nothing interrupts them within a second, so a spring would change little.
- **Highlight on a changed number, and a marker for an unacknowledged critical finding.** Optional in the specification; the second needs an acknowledge action the app does not have.
- **Reorders on a spring.** The specification allows a no-bounce spring in place of the timed curve. The engine still supports spatial springs, but neither style uses them.
- **Unfocused window.** New findings still appear without motion in the default mode.

### Added December 2026: Depth and Showcase

Two styles were added with the 3D views (Live 3D, Record). Neither comes from a published specification:
the research found no monitoring tool that draws in 3D, so these values are judgement and are recorded here
so they can be argued with.

| | Depth | Showcase |
|---|---|---|
| Base | Research, unchanged for everything 2D | Depth |
| Change of view | The view being left is captured as a picture and turned away about its edge while the new one scales from 0.955 to 1 and fades in | Same |
| 3D scenes entering | Settle on a no-bounce spring, slow step 333 ms, effect spring 500 ms | Same |
| At rest | Nothing moves | The scenes turn slowly, continuously |
| Rule broken | None | "Nothing continuous": deliberately, as an opt-in. Measured cost in the README's Overhead section |

The drift in Showcase stops whenever motion would be off anyway: window unfocused (in the default
setting), minimised, Windows' animation effects off. With motion off the 3D views still draw; they jump to
their values. Research stays the default.

## Principles

Each principle is stated as a rule, followed by the evidence. Most of the research was done on one-off transitions lasting one to two seconds that a viewer studies. No controlled study was found of animated versus static updates for a continuous monitoring task at about 1 Hz (gap declared in the notes), so every step from the research to "what a 1 Hz dashboard should do" is an inference and is marked low.

### Where the evidence comes from and how it is tagged

Everything here is distilled from two research notes in `research_notes/PcTuner motion features and faults/` (`design_system_motion_specs.md` and `dashboard_animation_practice.md`, both dated 2026-11-21) and from the code in `src/PcTuner.App`. No source was re-read for this document. The sixth draft, Research, is taken from the section "A motion specification for PcTuner" of `reports/PcTuner motion features and faults.md`, which is that report's own synthesis of the same notes. The code was read on 2026-11-21 while it was still being edited; if the code and this document disagree, the code is right and this document needs updating.

Confidence tags, carried over from the notes and not upgraded:

- **high**: the note author read it on the primary source.
- **high-proxy**: primary page text, but read through a reader proxy because the official page did not render to a plain fetch. This applies to every `m3.material.io` page.
- **medium**: a reputable secondary source, a legacy or superseded artifact, or a primary page seen only as an abstract or search summary.
- **low**: the note author's own inference, or an unverified vendor or blog page.
- **derived here**: arithmetic or a reading of the app's code made while writing this document. It has not been checked in the running app.

### 1. Animate a change to the same data; keep each mark tied to its datum

- Animated transitions beat an instant cut for tracking objects in every transition type tested, and for estimating change in scatter plots and grouped bars (high) — [Heer and Robertson 2007][heer].
- Guidelines from the same paper: intermediate states stay valid data graphics, the same operation always gets the same transition, and a mark is never reused for a different datum (high) — [Heer and Robertson 2007][heer].
- A mark that can be followed through the transition lets the viewer track by motion instead of rereading labels. Join by a stable key, never by index: persisting items move, entering and exiting items fade, unrelated content is cross-faded or cut (high) — [Bostock, Object Constancy][bostock-const]. That essay cites no perception research itself (high).
- Caution: an earlier review found most claimed benefits of animation were confounded, and that animations are often too fast or too complex to be perceived. The authors restrict that conclusion to teaching complex systems and name real-time change displays as the promising case, rarely tested (high) — [Tversky et al. 2002][tversky].
- For reading a trend, static history beat animation on accuracy, and animation was slowest when people explored on their own (high) — [Robertson et al. 2008][robertson]. The notes infer from this that history belongs in a static sparkline, not in watching a value move (low).

### 2. Finish well inside the update interval, then rest

- Most UI animations should last 100 to 500 ms, about 500 ms starts to drag, and the more often an animation occurs the shorter and subtler it should be (high) — [NN/g, animation duration][nng-duration].
- The research transitions were long: 1.25 s and 2 s (high) — [Heer and Robertson 2007][heer]; 1 s (high) — [Dragicevic et al. 2011][dragicevic]. Heer and Robertson add that transitions with little movement can probably be faster (high).
- Design systems put an ordinary transition at 200 to 300 ms: Fluent `durationNormal` 200 ms (high) — [fluentui durations.ts][fl-dur]; Carbon ordinary expansion 240 ms (high) — [Carbon][carbon]; WinUI normal 250 ms and Windows 11 entrances capped at 333 ms (high) — [Microsoft: Motion in Windows 11][ms-w11]; Atlassian medium entrance 250 ms (high) — [Atlassian: Applying motion][atl-apply]. Material is the outlier at 400 to 500 ms (high-proxy) — [M3: Applying easing and duration][m3-apply].
- The notes' inference for a 1 Hz display is a per-second value transition of roughly 150 to 300 ms, leaving each reading still for 70% or more of the second (low). No study gives an optimal duration as a fraction of the update interval (gap).

### 3. Move things together; stage only to separate different kinds of change; do not stagger

Staging means splitting a transition into steps by kind of change (make room, then enter). Stagger means offsetting the start times of similar elements. The evidence treats them differently.

- Staging: simple two-step staging helped tracking for zoom and filter transitions (p = 0.026), helped sorting bars only at the .10 level (p = 0.051), and hurt where two sub-transitions were squeezed into a short period. Heavy one-thing-at-a-time staging raised error. The authors say each stage should be timed around a full second and that dwell times need more study (high) — [Heer and Robertson 2007][heer].
- Stagger: a dedicated study found offset start times had a negligible or negative effect on tracking, attributed to lost common-motion grouping and less predictable start times (medium: abstract and search summary only, full text not fetched) — [Chevalier et al. 2014][chevalier].
- The notes reconcile the two: the staging benefit probably came from less occlusion and from separating kinds of change, not from offset starts, which argues for moving all displaced rows at once with one easing (low).
- Design systems disagree with the research on stagger, but they are talking about entrances of groups, not tracking of moving items. Carbon publishes the only number: 20 ms between items, the whole sequence within 500 ms (high) — [Carbon: Choreography][carbon-chor]. Fluent 2 prefers stagger for large sets with short offsets and drops it when it would take too long (high) — [Fluent 2: Motion][fl2]. Atlassian warns against several simultaneous animations competing (high) — [Atlassian: Motion][atl]. Whether an entrance stagger helps or harms on a dashboard is not settled by the notes.
- With springs, properties settling at slightly different times is treated as natural, not as a fault (high) — [WWDC23: Animate with springs][wwdc23].

### 4. Things already on screen ease in and out; nothing that moves is linear

- Slow-in/slow-out pacing gave the lowest tracking error of four pacings (0.28 against 0.49 for constant speed and 0.65 for fast-in/fast-out on generated data), with constant speed second (high) — [Dragicevic et al. 2011][dragicevic]. Predictability through slow-in/slow-out is also one of Heer and Robertson's guidelines (high) — [Heer and Robertson 2007][heer].
- Every system that selects easing by direction publishes a separate on-screen curve (values in "Reference values"). Carbon names sorting rows as a use of its standard curve (high) — [Carbon][carbon].
- Conflicts. Polaris and Lightning choose easing by who triggered the motion, not by direction (high) — [polaris-tokens motion.ts][polaris], [SLDS v1: Kinetics][slds-move]. Linear is reserved for constant-rate motion such as spinners by Apple, Fluent 2 and Polaris, while Lightning prescribes it for fades and colour (high) — [WWDC23][wwdc23], [Fluent 2: Motion][fl2], [SLDS v1: Kinetics][slds-move].
- Not covered: the study tested a symmetric slow-in/slow-out curve over one second. The on-screen curves the design systems publish are weighted toward deceleration (derived here from their control points). The notes contain no test of whether an asymmetric curve tracks as well.

### 5. Arrivals decelerate, departures accelerate, and an exit is never slower than its entrance

- Material, WinUI, Atlassian and Carbon all pair decelerating curves with entrances and accelerating curves with exits, and all make exits shorter (high, high-proxy for Material) — [M3: Applying easing and duration][m3-apply], [Microsoft: Motion in practice][ms-practice], [Atlassian: Motion][atl], [Carbon][carbon].
- Published pairs: Material 400 ms in and 200 ms out, or 250 and 200 (high-proxy) — [M3][m3-apply]; WinUI 300 in and 150 out (high) — [Microsoft: Motion in practice][ms-practice]; Windows 11 entrances at 167, 250 or 333 ms with both exit types fixed at 167 ms (high) — [Microsoft: Motion in Windows 11][ms-w11]; Atlassian exits 50 or 100 ms shorter than the matching entrance (high) — [Atlassian: Applying motion][atl-apply]; NN/g 300 ms in and 200 to 250 ms out (high) — [NN/g, animation duration][nng-duration].
- Exit-to-entrance ratios across those sources run from 0.5 to 1.0; "exit is the entrance minus one ladder step, never slower" satisfies all of them (low, notes' inference).
- A permanent exit accelerates away; a recallable one (a drawer or side panel) uses the on-screen curve and stops just out of view (high-proxy) — [M3][m3-apply]; (high) — [Carbon][carbon].
- A view should leave the way it came (high) — [Apple HIG: Motion][hig-motion]; elements open from and exit toward their trigger (high) — [Atlassian: Applying motion][atl-apply].
- Conflicts. Microsoft's two pages disagree: the timing-and-easing page gives exits the accelerate curve (1, 0, 1, 1), the Windows 11 table gives "Direct Exit" the decelerate curve (0, 0, 0, 1) with a mandatory fade and keeps (1, 0, 1, 1) for "Gentle Exit" (high that both say this) — [Microsoft: Timing and easing][ms-timing], [Microsoft: Motion in Windows 11][ms-w11]. Polaris tells teams to use its ease-in and ease-out curves sparingly (high) — [polaris-tokens motion.ts][polaris]. Spectrum's one visible pairing is symmetric, 190 ms each way (high) — [@spectrum-css/vars][sp-vars].

### 6. Start from what is on screen; use a spring where the target can change mid-flight

- A timing curve is continuous only when it starts from rest. It cannot accept an initial velocity, so retargeting it produces an abrupt change. A spring stays continuous in position and velocity (high) — [WWDC23: Animate with springs][wwdc23].
- A retargeted spring uses its current velocity as the start velocity toward the new target (high) — [WWDC23][wwdc23]; SwiftUI documents the same for successive springs on one property (high) — [SwiftUI: Animation][sw-animation].
- Compose's documentation says a spring handles interruption more smoothly than duration-based specs because velocity is continuous when the target changes (high) — [Android: customize animations][android-customize]. The AndroidX spring advances half a frame toward the old target, then switches, carrying value and velocity (high) — [AndroidX SpringAnimation.java][ax-springanim-src].
- Material's springs are intended for gestures, interruption and retargeting; its bezier conversions are only for animations that cannot be interrupted (high-proxy) — [M3: Motion, how it works][m3-how], [M3: Motion specs][m3-specs].
- Not every "spring" does this: Motion's duration-based springs start from rest and ignore velocity (high) — [Motion: transitions][motion-trans].
- A spring's settling time is unpredictable and differs from its perceptual duration; do not gate user-facing changes on it (high) — [WWDC23][wwdc23].
- Conflicts and weakness. Apple makes a bounce-0 spring the default and Material calls its duration tokens legacy, but Windows 11's standard table is all cubic-bezier, Microsoft presents springs as a livelier accent, and Carbon, Polaris, Atlassian, Spectrum and Lightning publish no spring tokens (high, high-proxy for Material) — [WWDC23][wwdc23], [M3: Motion specs][m3-specs], [Microsoft: Motion in Windows 11][ms-w11], [Microsoft: Spring animations][ms-spring]. No source gives a quantitative comparison of springs and easing (gap).
- The notes infer that retargeting every second is exactly the case springs handle well (low).

### 7. A value that must be read exactly never overshoots, never rescales, and changes at most once a second

- Alphanumeric values a user must read reliably should not update more than once per second; values used only for rate of change or gross magnitude may update two to five times per second (high) — [NUREG-0700 Rev. 3, guideline 1.4-3][nureg].
- The notes infer that a count-up tween paints dozens of values per second that were never measured, which makes the number unreadable while it runs, so a tween suits rarely changing headline figures and not a 1 Hz readout (low). No source states this risk directly; it is inferred from the NUREG guideline (gap). No usability study compares count-up, rolling digits, crossfade and flash (gap).
- Properties that must not overshoot use critically damped springs: Material's "effects" tokens have damping 1 for colour and opacity (high) — [MDC-Android Motion.md][mdc]. Apple's guidance is to start at 100% damping and add bounce only for a reason, chiefly gesture momentum (high) — [WWDC18: Designing Fluid Interfaces][wwdc18].
- The notes infer that damping ratio 1 is the defensible choice for bars and numbers, because any overshoot briefly shows a value beyond the real one and breaks the valid-intermediate-states guideline (low).
- Axis rescaling made change estimation harder in every condition tested; common scales across timesteps are recommended, and where a rescale is unavoidable it should be staged before the value change (high) — [Heer and Robertson 2007][heer].
- Animated numbers need tabular figures so digits do not shift sideways (high) — [MDN: font-variant-numeric][mdn-fvn], [NumberFlow][numberflow]. The font must actually ship them (medium: search summary of practitioner posts) — [Go Make Things][gmt].

### 8. Stabilise the order before animating it

- A ranked list that re-sorts on noisy values turns noise into motion. The published defence comes from alarm management: a deadband so a state only flips once the value has moved past the limit by a margin (medium: a consultancy quoting EEMUA 191) — [exida][exida]; on-delay and off-delay timers (low: search summaries of vendor posts, with one conflicting figure) — [Hexagon][hexagon], [Emerson][emerson].
- The notes map these onto ranking: overtake only past a margin, require the new order to hold for N samples, or hold a row for a minimum dwell after it moves; sorting on a smoothed key is a fourth option that adds lag (low).
- Deterministic tie-breaking stops tied rows swapping on refresh (low: search summaries of forum and tutorial posts) — [Discourse Meta][discourse], [Hello Interview][hello].
- No HCI study was found on rank-jitter suppression; all of this is transferred from process-alarm practice (gap).

### 9. Ration attention-getting motion; show severity with static colour and position

- Motion is the most reliable peripheral cue: missed targets rose from 6% near the focus to 25% in the periphery with colour cues and stayed under 2% with motion cues (high) — [Bartram et al. 2003][bartram].
- Distraction ranking: blinking least, then small linear oscillation, then zooming, with travelling motion most distracting. The authors recommend a slow, small, anchored oscillation, and note that blinking stops working when many items do it at once (high) — [Bartram et al. 2003][bartram].
- Peripheral vision picks up motion even when it means nothing, and overlapping animations weaken each other (high) — [NN/g, role of animation][nng-role].
- Control-room guidance: flash only for an urgent need for attention, never for routine information and not on text that must be read; flash a separate marker instead of the text; only a small area at a time; provide an acknowledge control (high) — [NUREG-0700 Rev. 3, guidelines 1.3.10-9 to 1.3.10-13][nureg].
- The highest-priority alarm should be the most prominent; use redundant codes such as colour plus location; each coding technique should carry one meaning (high) — [NUREG-0700 Rev. 3, section 4.2.6.1][nureg].
- Summaries of ISA-101 practice say flashing is reserved for unacknowledged alarms and decorative animation is removed (low: vendor and study-guide pages; the standard was not read) — [Control.com][controlcom], [Tatsoft][tatsoft].
- The notes' attention ladder: severity by static colour and position; a one-shot entrance of 200 to 300 ms when a card appears; a small anchored oscillation or marker blink only for unacknowledged critical alerts; nothing travelling across the screen. Reorder cards only on a severity change. Apply deadband and delays to the alert condition before any animation, because a chattering alert replays its entrance each time (all low).
- No controlled study was found on fatigue caused specifically by animated alerts in software dashboards (gap).

### 10. Stay under the flashing limits

- Nothing may flash more than three times in any one second unless below the general and red flash thresholds. A general flash is a pair of opposing luminance changes of 10% or more where the darker state is below 0.80; a red flash is any pair of opposing transitions involving saturated red (high) — [WCAG 2.3.1][wcag231].
- A single flashing area under 21,824 square pixels passes if nothing else is flashing, on the reference 1024 by 768 display; other displays need the formula in the technique (high) — [WCAG technique G176][g176]. The Understanding page as fetched also gives 341 by 256 pixels, which is the whole 10-degree field; the two W3C pages appear inconsistent and the smaller figure is the one to design to (medium: not resolved) — [WCAG 2.3.1][wcag231], [G176][g176].
- Blinking at three or more times a second counts as flashing (high) — [WCAG 2.2.2][wcag222].
- Moving, blinking or scrolling content that starts automatically, lasts more than five seconds and sits beside other content needs a way to pause, stop or hide it unless essential; resuming real-time data should jump to current data (high) — [WCAG 2.2.2][wcag222].
- Control-room rates: no more than two flash rates; a single rate of roughly 2 to 3 per second; alarm flashing at 3 to 5 per second (high) — [NUREG-0700 Rev. 3][nureg].
- Conflict: NUREG's alarm rate of 3 to 5 per second meets or exceeds WCAG's limit of three. The notes reconcile them by flashing at 2 to 3 Hz, on a small marker, one item at a time, without saturated red, and observe that a pulse at about 1 Hz or a luminance change under 10% is outside the WCAG definition of a flash (low).

### 11. Reduced motion replaces travel with fades; "animations off" means instant

- Apple: reduce automatic and repetitive animation, tighten springs, replace x/y/z transitions with fades (high) — [Apple HIG: Accessibility][hig-a11y]. Material: subtle fades in place of sliding or scaling, decorative effects off (high-proxy) — [M3: Applying transitions][m3-trans].
- Atlassian goes instant when reduced motion is active (high) — [Atlassian: Motion][atl]. Fluent UI React defaults to the same animation at 1 ms (medium: from search summaries of pull requests, not read in source) — [fluentui PR 33353 (mirror)][fl-pr], [@fluentui/react-motion diff][fl-diff].
- The smallest animation Windows 11 defines is an 83 ms linear opacity fade (high) — [Microsoft: Motion in Windows 11][ms-w11].
- Colour and opacity changes that do not alter perceived size, shape or position are not "motion animation" under WCAG 2.3.3, so a pure crossfade is exempt (high) — [WCAG 2.3.3][wcag233].
- Do not let motion be the only carrier of information (high) — [Apple HIG: Motion][hig-motion]; make sure the same message can be read statically (high) — [Carbon][carbon].
- A reduced-motion preference can change while the app runs; script-driven animation must listen for the change (high, stated for browsers) — [web.dev: prefers-reduced-motion][webdev-prm].
- Conflict: the systems split between substituting fades (Apple, Material) and going instant (Atlassian, Fluent UI React). The notes suggest treating "fade only" as the reduced level and "instant" as what happens when the OS animation setting is off, since the Windows setting is a boolean (low). No Microsoft page read says what a Windows desktop app should substitute, and the WPF setting `SystemParameters.ClientAreaAnimation` was not researched (gap).

### 12. An idle dashboard draws nothing

- Rest detection in Android: a spring stops when both speed and distance to target are under thresholds tied to the smallest visible change (one pixel for position, 1/256 for alpha, value range divided by pixel range for a custom property), then snaps to the target (high) — [Android: DynamicAnimation][android-dyn], [AndroidX SpringForce.java][ax-springforce-src].
- Animating only transform and opacity avoids layout and paint work; in one example the layout-animating version dropped 50% of frames against 1% (high, measured in a browser) — [web.dev: animations guide][webdev-anim].
- Frame-time consistency predicts perceived quality better than average frame rate (high, but from a 33-person study of game players, not dashboards) — [Liu, Claypool et al. 2023][liu].
- The notes infer that the main power lever is duty cycle: animating about 300 ms after each update and then requesting no frames leaves the display idle about 70% of the time, while a continuous scroll or looping pulse keeps the pipeline awake (low). No measurement in watts or battery percentage was found for continuous UI animation (gap); treat any battery claim as reasoning.

## Reference values

Token names and numbers are recorded exactly as the notes give them. Curves are written as the four cubic-bezier control values. The confidence column is the notes' tag for that row.

### Duration ladders

| System | Steps (ms) | Confidence | Source |
|---|---|---|---|
| Material 3, legacy tokens `motionDurationShort1` to `ExtraLong4` | 50, 100, 150, 200 / 250, 300, 350, 400 / 450, 500, 550, 600 / 700, 800, 900, 1000 | high | [MDC-Android Motion.md][mdc] |
| Fluent 2 web `@fluentui/tokens` | `durationUltraFast` 50, `Faster` 100, `Fast` 150, `Normal` 200, `Gentle` 250, `Slow` 300, `Slower` 400, `UltraSlow` 500 | high | [fluentui durations.ts][fl-dur] |
| WinUI 3 theme resources | `ControlFasterAnimationDuration` 83, `ControlFastAnimationDuration` 167, `ControlNormalAnimationDuration` 250 | high | [Microsoft: Timing and easing][ms-timing] |
| Windows 11 property table | 83 (fade only), 167, 250, 333 | high | [Microsoft: Motion in Windows 11][ms-w11] |
| Apple | none published; springs are specified by duration and bounce | high | [Apple HIG: Motion][hig-motion] |
| Carbon | `duration-fast-01` 70, `fast-02` 110, `moderate-01` 150, `moderate-02` 240, `slow-01` 400, `slow-02` 700 | high | [Carbon][carbon] |
| Polaris `motion-duration-*` | 0, 50, 100, 150, 200, 250, 300, 350, 400, 450, 500, 5000 | high | [polaris-tokens motion.ts][polaris] |
| Atlassian, new foundation (early access, behind a feature flag) | `instant` 0, `xxshort` 50, `xshort` 100, `short` 150, `medium` 200, `long` 250, `xlong` 400, `xxlong` 600 | high | [Atlassian: Motion][atl], [Applying motion][atl-apply] |
| Atlassian, legacy `@atlaskit/motion` | `none` 0, `small` 100, `medium` 350, `large` 700; `durationStep` 25 | high that the package holds them; superseded | [durations.js][atl-dur] |
| Salesforce Kinetics (SLDS 1 archive) | `--kx-duration-xshort` 75, `short` 150, `normal` 250, `long` 400, `xlong` 600 | high for the archived page; medium as current practice | [SLDS v1: Kinetics][slds-move], [Implementing Kinetics][slds-impl] |
| Salesforce legacy tokens | `$duration-instantly` 0, `immediately` 50, `quickly` 100, `promptly` 200, `slowly` 400, `paused` 3200 | high for the archived page | [SLDS v1: Design tokens][slds-tokens] |
| Adobe Spectrum `--spectrum-animation-duration-*` | 0, 130, 160, 190, 220, 250, 300, 350, 400, 450, 500, 1000, 2000, 3000 (token suffixes 0, 100 to 1000, 2000, 4000, 6000) | high that the packages hold them; medium as guidance | [@spectrum-css/tokens][sp-tokens] |

Notes:

- The MDC-Android file contradicts itself: its transition-defaults table labels `motionDurationLong1` as 300 ms and uses the Material 2 curve (0.4, 0, 0.2, 1) under the name "standard" (high that the inconsistency exists) — [MDC-Android Motion.md][mdc].
- WinUI's 83, 167, 250 and 333 ms are 5, 10, 15 and 20 frames at 60 Hz (low, notes' inference).
- A rough shared ladder: 50 to 110 ms for micro-interactions, 150 to 200 ms small, 240 to 300 ms medium, 400 to 500 ms large, above 600 ms only for full-screen or dimming (low, notes' inference).

### What each step is for

| System | Rule | Confidence | Source |
|---|---|---|---|
| Material 3 | Emphasized: 500 ms on screen, 400 ms entering, 200 ms exiting. Standard: 300, 250, 200. Emphasized for most transitions, standard for small utility ones | high-proxy | [M3: Applying easing and duration][m3-apply] |
| Windows 11 | Entrance and point-to-point moves 167, 250 or 333 ms; both exits 167 ms; minimum fade 83 ms | high | [Microsoft: Motion in Windows 11][ms-w11] |
| WinUI | Page forward: out 150 ms, in 300 ms sliding 150 px. Expand 300 ms, contract 150 ms | high | [Microsoft: Motion in practice][ms-practice] |
| Carbon | 70 button and toggle; 110 fade; 150 small expansion and short moves; 240 expansion and toast; 400 large expansion and important notifications; 700 background dimming. Micro-interactions in a 90 to 120 ms band | high | [Carbon][carbon] |
| Atlassian | 50 list-item hover; 100 pressed states and popup exit; 150 popup enter; 200 modal and flag exit; 250 modal and flag enter; 400 page-level; 600 onboarding. Interactions 50 to 150 ms, transitions 150 to 400 ms; anything triggered dozens of times a day under 150 ms | high | [Atlassian: Motion][atl], [Applying motion][atl-apply] |
| Atlassian component pairs | Popup 150 in, 100 out; flag 250 in, 200 out; modal 250 in, 200 out | high for the flag; medium for popup and modal (table columns looked swapped in the fetched page) | [Atlassian: Applying motion][atl-apply] |
| Salesforce Kinetics | Small elements 75 or 150; medium 250; large 400 or 600 | high for the archived page | [SLDS v1: Kinetics][slds-move] |
| NN/g | About 100 ms for a toggle; 200 to 300 ms for a modal; up to 400 ms for large moves; entrance 300, exit 200 to 250 | high | [NN/g, animation duration][nng-duration] |
| Fluent 2, Polaris, Spectrum | No published mapping from duration token to use was found | gap | [Fluent 2: Motion][fl2] |

Every system says duration should grow with size or distance, and none publishes a formula (high for the statements; the missing formula is a declared gap) — [MDC-Android Motion.md][mdc], [Carbon][carbon], [Fluent 2: Motion][fl2], [Atlassian: Motion][atl].

### Easing curves by role

| System | Entering | Leaving | Already on screen | Confidence | Source |
|---|---|---|---|---|---|
| Material 3 standard | (0, 0, 0, 1) | (0.3, 0, 1, 1) | (0.2, 0, 0, 1) | high | [MDC-Android Motion.md][mdc] |
| Material 3 emphasized | (0.05, 0.7, 0.1, 1) | (0.3, 0, 0.8, 0.15) | two-segment path, not one bezier (see below) | high | [MDC-Android Motion.md][mdc] |
| WinUI baseline | (0, 0, 0, 1) | (1, 0, 1, 1) | a "Standard" easing is named in examples without a value | high | [Microsoft: Timing and easing][ms-timing], [Motion in practice][ms-practice] |
| Windows 11 | Direct Entrance (0, 0, 0, 1) | Direct Exit (0, 0, 0, 1), always with a fade; Gentle Exit (1, 0, 1, 1) | Point to Point (0.55, 0.55, 0, 1) | high | [Microsoft: Motion in Windows 11][ms-w11] |
| Carbon productive | (0, 0, 0.38, 0.9) | (0.2, 0, 1, 0.9) | (0.2, 0, 0.38, 0.9) | high | [Carbon][carbon] |
| Carbon expressive | (0, 0, 0.3, 1) | (0.4, 0.14, 1, 1) | (0.4, 0.14, 0.3, 1) | high | [Carbon][carbon] |
| Atlassian, new foundation | ease-out bold (0, 0.4, 0, 1); ease-out practical (0.4, 1, 0.6, 1) | ease-in practical (0.6, 0, 0.8, 0.6) | ease-in-out bold (0.4, 0, 0, 1) | high for the values; low for pairing them with the token names `motion.easing.out.bold`, `in.practical`, `inout.bold` | [Atlassian: Motion][atl], [Applying motion][atl-apply] |
| Atlassian, legacy | `easeOut` (0.2, 0, 0, 1) | `easeIn` (0.8, 0, 0, 0.8) | `easeInOut` (0.15, 1, 0.3, 1) | high that the package holds them; superseded | [curves.js][atl-curve] |
| Salesforce Kinetics | `--kx-ease-out` (0, 0.3, 0.15, 1) | `--kx-ease-in` (0.3, 0, 1, 0.3) | `--kx-ease-in-out` (0.3, 0, 0.15, 1) | high for the archived page | [SLDS v1: Kinetics][slds-move] |
| Spectrum | ease-out (0, 0, 0.4, 1) | ease-in (0.5, 0, 1, 1) | ease-in-out (0.45, 0, 0.4, 1) | high that the packages hold them; medium as guidance | [@spectrum-css/tokens][sp-tokens] |
| Polaris (selects by trigger, not direction) | `motion-ease-out` (0.19, 0.91, 0.38, 1), use sparingly | `motion-ease-in` (0.42, 0, 1, 1), use sparingly | `motion-ease` (0.25, 0.1, 0.25, 1) for user interactions; `motion-ease-in-out` (0.42, 0, 0.58, 1) for system-triggered | high | [polaris-tokens motion.ts][polaris] |

Three systems publish exactly (0, 0, 0, 1) as the entering curve: WinUI, Fluent `curveDecelerateMid` and Material standard decelerate (low, notes' observation across the tables).

### Other published curves

| System | Token | Value | Confidence | Source |
|---|---|---|---|---|
| Fluent 2 web | `curveAccelerateMax` | (0.9, 0.1, 1, 0.2) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveAccelerateMid` | (1, 0, 1, 1) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveAccelerateMin` | (0.8, 0, 0.78, 1) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveDecelerateMax` | (0.1, 0.9, 0.2, 1) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveDecelerateMid` | (0, 0, 0, 1) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveDecelerateMin` | (0.33, 0, 0.1, 1) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveEasyEaseMax` | (0.8, 0, 0.2, 1) | high | [fluentui curves.ts][fl-curve] |
| Fluent 2 web | `curveEasyEase` | (0.33, 0, 0.67, 1) | high | [fluentui curves.ts][fl-curve] |
| Material 3 | `motionEasingEmphasizedInterpolator` | path `M 0,0 C 0.05, 0, 0.133333, 0.06, 0.166666, 0.4 C 0.208333, 0.82, 0.25, 1, 1, 1` | high | [MDC-Android Motion.md][mdc] |
| Windows 11 | Strong Entrance, three keyframes | (0.85, 0, 0, 1) for 167 ms; (0.85, 0, 0.75, 1) for 167 ms; (0.85, 0, 0, 1) for 333 ms | high | [Microsoft: Motion in Windows 11][ms-w11] |
| Atlassian, legacy | `easeIn40Out`, `easeIn60Out`, `easeIn80Out` | (0.4, 0, 0, 1), (0.6, 0, 0, 1), (0.8, 0, 0, 1) | high; superseded | [curves.js][atl-curve] |
| Salesforce Kinetics | `--kx-ease-under` (anticipation) | (0.7, 0, 0.7, -0.75) | high for the archived page | [SLDS v1: Kinetics][slds-move] |
| Salesforce Kinetics | `--kx-ease-over` (overshoot) | (0.3, 1.75, 0.3, 1) | high for the archived page | [SLDS v1: Kinetics][slds-move] |
| Salesforce Kinetics | `--kx-ease-under-over` | (0.7, -0.4, 0.4, 1.4) | high for the archived page | [SLDS v1: Kinetics][slds-move] |
| Salesforce Kinetics | `--kx-ease-ripple` | (0.35, 0.01, 0.62, 0.99) | high for the archived page | [SLDS v1: Kinetics][slds-move] |
| Motion (library) | default tween for opacity and colour, 0.3 s | (0.25, 0.1, 0.35, 1) | high | [framer-motion default-transitions][fm-defaults] |
| All | linear | (0, 0, 1, 1) | high | sources above |

Fluent 2 publishes no rule mapping each curve token to a use (gap) — [Fluent 2: Motion][fl2].

### Spring parameters in design systems

| System | Token or preset | Damping ratio | Stiffness or period | Confidence | Source |
|---|---|---|---|---|---|
| Material 3, standard scheme | fast spatial | 0.9 | stiffness 1400 | high | [AndroidX StandardMotionTokens.kt][ax-std] |
| Material 3, standard scheme | default spatial | 0.9 | stiffness 700 | high | [AndroidX StandardMotionTokens.kt][ax-std] |
| Material 3, standard scheme | slow spatial | 0.9 | stiffness 300 | high | [AndroidX StandardMotionTokens.kt][ax-std] |
| Material 3, expressive scheme | fast spatial | 0.6 | stiffness 800 | high | [AndroidX ExpressiveMotionTokens.kt][ax-exp] |
| Material 3, expressive scheme | default spatial | 0.8 | stiffness 380 | high | [AndroidX ExpressiveMotionTokens.kt][ax-exp] |
| Material 3, expressive scheme | slow spatial | 0.8 | stiffness 200 | high | [AndroidX ExpressiveMotionTokens.kt][ax-exp] |
| Material 3, both schemes | fast, default, slow effects | 1.0 | stiffness 3800, 1600, 800 | high | [AndroidX StandardMotionTokens.kt][ax-std] |
| Windows Composition, offset | normal, dampened, less dampened | 0.8, 0.85, 0.65 | period 50, 50, 60 ms | high | [Microsoft: Spring animations][ms-spring] |
| Windows Composition, scale or size | normal, dampened, less dampened | 0.7, 0.8, 0.6 | period 50, 50, 60 ms | high | [Microsoft: Spring animations][ms-spring] |
| SwiftUI `spring(duration:bounce:)` | default | bounce 0.0 | duration 0.5 s | high | [SwiftUI: spring(duration:bounce:)][sw-spring] |
| SwiftUI `spring(response:dampingFraction:)` | legacy default | 0.825 | response 0.5 | high | [SwiftUI: spring(response:dampingFraction:)][sw-spring-legacy] |
| SwiftUI `interactiveSpring` | default | 0.86 | response 0.15, blend 0.25 | high | [SwiftUI: interactiveSpring][sw-interactive] |
| SwiftUI `.smooth`, `.snappy`, `.bouncy` | presets | not published | not published | gap | [SwiftUI: Spring][sw-springtype] |

Selection rules:

- Material: spatial tokens for position, size, rotation and corner radius, which may overshoot; effects tokens for colour and opacity, which never do (high-proxy; high in the Android doc) — [M3: Motion, how it works][m3-how], [MDC-Android Motion.md][mdc].
- Material picks the speed by size: fast for small components, default for partial-screen, slow for full-screen (high) — [MDC-Android Motion.md][mdc].
- Material recommends the expressive scheme as the default for most products and the standard scheme for utilitarian ones, and still advises against bouncy springs for common transitions (high-proxy) — [M3: Motion, how it works][m3-how], [M3: Applying transitions][m3-trans].
- Apple on bounce: 0 is the general default; about 0.15 is brisker with barely visible bounce; about 0.3 is noticeably bouncy; above about 0.4 is likely too much for UI. Choose duration first, then bounce (high) — [WWDC23][wwdc23].
- Microsoft recommends damping ratios of 0.6 to 0.85 and frames springs as a livelier alternative to a bezier (high) — [Microsoft: Spring animations][ms-spring].
- Only the phone-default Material values were verified; per-form-factor values rendered as placeholders (gap).

### Spring defaults in libraries

| Library | Default | Confidence | Source |
|---|---|---|---|
| Android `SpringForce` | damping ratio 0.5 (`MEDIUM_BOUNCY`), stiffness 1500 (`MEDIUM`). Constants: damping 0.2, 0.5, 0.75, 1.0; stiffness 10000, 1500, 200, 50 | high | [Android: SpringForce][android-springforce] |
| Jetpack Compose `spring` | `DampingRatioNoBouncy`, `StiffnessMedium` | high for the constant names; numbers not shown on the page | [Android: customize animations][android-customize] |
| Motion, x, y and rotate with no transition given | stiffness 500, damping 25, restSpeed 10 | high | [framer-motion default-transitions][fm-defaults] |
| Motion, scale | stiffness 550, damping 30 | high | [framer-motion default-transitions][fm-defaults] |
| Motion, spring with no parameters | stiffness 100, damping 10, mass 1, bounce 0.3, visual duration 0.3 s | high from the package build; the docs page disagrees (medium) | [motion-dom spring][motion-dom], [Motion: transitions][motion-trans] |
| React Spring | tension 170, friction 26, mass 1. Presets: gentle 120/14, wobbly 180/12, stiff 210/20, slow 280/60, molasses 280/120 | high | [react-spring constants.ts][rs-const], [AnimationConfig.ts][rs-config] |

On one scale, by the note author's arithmetic (low): Motion's x/y default has a damping ratio of about 0.56 and a period of about 0.28 s; React Spring's default about 1.0 and 0.48 s; SwiftUI's legacy default 0.825 and 0.5 s; Android's Views default 0.5 and about 0.16 s.

### Converting between spring vocabularies

| Relation | Confidence | Source |
|---|---|---|
| Damping ratio = damping / (2 × sqrt(mass × stiffness)); angular frequency = sqrt(stiffness / mass) | high | [Ryan Juckett, Damped Springs][juckett] |
| Ratio 0 undamped; between 0 and 1 oscillates; 1 critical, the fastest approach without oscillation; above 1 slower, no oscillation | high | [Ryan Juckett][juckett], [Android: SpringForce][android-springforce], [Microsoft: Spring animations][ms-spring] |
| Apple: mass = 1, stiffness = (2π / duration)² | high | [WWDC23][wwdc23] |
| Apple: damping = (1 − bounce) × 4π / duration for bounce of 0 or more | medium: the transcript was garbled and the note author reconstructed it; it reproduces Apple's documented example (duration 0.5, bounce 0.3 gives stiffness 157.9, damping 17.6) | [WWDC23][wwdc23], [SwiftUI: Spring][sw-springtype] |
| So damping ratio = 1 − bounce, and perceptual duration = 2π / sqrt(stiffness) at unit mass | low, notes' derivation | none |
| React Spring with `frequency`: tension = (2π / frequency)² × mass; friction = 4π × damping × mass / frequency | high | [react-spring AnimationConfig.ts][rs-config] |

Material's tokens in Apple's terms, assuming unit mass, which the note author did not verify in the Compose source (all low):

| Material token | Damping, stiffness | Approximate bounce | Approximate perceptual duration |
|---|---|---|---|
| Standard fast spatial | 0.9, 1400 | 0.1 | 0.17 s |
| Standard default spatial | 0.9, 700 | 0.1 | 0.24 s |
| Standard slow spatial | 0.9, 300 | 0.1 | 0.36 s |
| Expressive fast spatial | 0.6, 800 | 0.4 | 0.22 s |
| Expressive default spatial | 0.8, 380 | 0.2 | 0.32 s |
| Expressive slow spatial | 0.8, 200 | 0.2 | 0.44 s |
| Effects fast, default, slow | 1.0; 3800, 1600, 800 | 0 | 0.10, 0.16, 0.22 s |

A fixed duration that stands in for a spring should be about twice the perceptual duration, because it approximates time to settle (low, notes' inference from the table below).

### Material's bezier stand-ins for its springs

For use only where a real spring is unavailable and nothing can interrupt the animation. All high-proxy — [M3: Motion specs][m3-specs].

| Scheme | Token | Curve | Duration |
|---|---|---|---|
| Expressive | fast spatial | (0.42, 1.67, 0.21, 0.90) | 350 ms |
| Expressive | default spatial | (0.38, 1.21, 0.22, 1.00) | 500 ms |
| Expressive | slow spatial | (0.39, 1.29, 0.35, 0.98) | 650 ms |
| Standard | fast spatial | (0.27, 1.06, 0.18, 1.00) | 350 ms |
| Standard | default spatial | (0.27, 1.06, 0.18, 1.00) | 500 ms |
| Standard | slow spatial | (0.27, 1.06, 0.18, 1.00) | 750 ms |
| Both | fast effects | (0.31, 0.94, 0.34, 1.00) | 150 ms |
| Both | default effects | (0.34, 0.80, 0.34, 1.00) | 200 ms |
| Both | slow effects | (0.34, 0.88, 0.34, 1.00) | 300 ms |

The spatial curves have control values above 1. The notes flag, from general knowledge and not from a fetched source, that WPF `KeySpline` cannot express those (low, not researched). The app's own `CubicBezierEase` in `Motion.cs` evaluates the bezier directly; whether it handles out-of-range values correctly has not been tested (derived here).

### Spring rest thresholds

| Implementation | At rest when | Confidence | Source |
|---|---|---|---|
| AndroidX | distance under a value threshold and speed under that threshold × 62.5; then snap to target. The value threshold is the minimum visible change: 1 pixel for position, 0.1 degree, 1/256 alpha, 0.002 scale; a custom property uses value range divided by pixel range | high | [AndroidX SpringForce.java][ax-springforce-src], [Android: DynamicAnimation][android-dyn] |
| Motion | speed at or under `restSpeed` and distance at or under `restDelta`; defaults 2 and 0.5, or 0.01 and 0.005 for journeys under 5 units | high from the package build | [motion-dom spring][motion-dom] |
| React Spring | precision = the smaller of 1 and 0.001 × the journey; rest velocity = precision / 10 | high | [react-spring SpringValue.ts][rs-value] |
| PcTuner `Springs.cs` | distance at or under 0.001 × the journey and speed at or under 0.01 × the journey per second; then snap | read from code | `src/PcTuner.App/Springs.cs` |

Android and Motion solve the spring in closed form; React Spring integrates in 1 ms steps (high) — [AndroidX SpringForce.java][ax-springforce-src], [motion-dom spring][motion-dom], [react-spring SpringValue.ts][rs-value].

### Stagger and travel distance

| System | Value | Confidence | Source |
|---|---|---|---|
| Carbon | 20 ms between staggered items; whole sequence within 500 ms; shrink the per-item delay for long lists | high | [Carbon: Choreography][carbon-chor] |
| Carbon entrance order | shell and navigation, static body, dynamic content such as table data, primary action, data visualisations | high | [Carbon: Choreography][carbon-chor] |
| Fluent 2 | short offsets, no number published; the default of Fluent UI React's `Stagger` could not be found | high for the guidance; the number is a gap | [Fluent 2: Motion][fl2] |
| Material 3, Apple, Atlassian, Polaris, Salesforce, Spectrum | no stagger interval found | gap | none |
| WinUI page transition | 150 px slide | high | [Microsoft: Motion in practice][ms-practice] |
| Polaris appear-above and appear-below | one `space-100` step with a fade from 0 to 1 | high | [polaris-tokens motion.ts][polaris] |
| Polaris `motion-keyframes-pulse` | scale 0.85 to 2.5 while fading out | high | [polaris-tokens motion.ts][polaris] |
| Atlassian scale-in | 95% to 100% | high | [Atlassian: Applying motion][atl-apply] |

Carbon's cap and step imply about 25 staggered items before the delay must shrink (low, notes' arithmetic).

### Perception, update-rate and flashing limits

| Limit | Value | Confidence | Source |
|---|---|---|---|
| Feels instantaneous | 0.1 s | high (figures attributed to Miller 1968 and Card et al. 1991, not read directly) | [NN/g, response times][nng-response] |
| Train of thought kept | 1 s | high | [NN/g, response times][nng-response] |
| Frame budget at 60 fps | about 10 ms of work per frame | high, stated for browsers | [web.dev: RAIL][rail] |
| Exact readout update rate | at most once per second | high | [NUREG-0700 Rev. 3, 1.4-3][nureg] |
| Rate-of-change indicator update rate | 2 to 5 per second | high | [NUREG-0700 Rev. 3, 1.4-3][nureg] |
| Flashes per second, any content | no more than 3 | high | [WCAG 2.3.1][wcag231] |
| Flashing area that passes alone | under 21,824 square pixels on the 1024 by 768 reference display | high | [G176][g176] |
| Auto-started motion beside other content | over 5 s needs pause, stop or hide | high | [WCAG 2.2.2][wcag222] |
| Flash rates, control room | one rate: 2 to 3 per second, at least 50 ms on; two rates: at least 2 Hz apart, between 0.8 and 5 Hz; on-time at least equal to off-time | high | [NUREG-0700 Rev. 3, 1.3.10-12 and 1.3.10-15][nureg] |
| Alarm flash rate, control room | 3 to 5 per second; a cleared alarm may flash at half rate | high | [NUREG-0700 Rev. 3, section 4.2.6.2][nureg] |
| Starting deadbands attributed to EEMUA 191 | flow 5%, level 2%, pressure 2%, temperature 1%, composition 1% of range | medium (a consultancy quoting the guideline; another source gives 5% for level) | [exida][exida], [Hexagon][hexagon] |
| Data-grid cell flash defaults | 500 ms flash then 1000 ms fade | high | [AG Grid][aggrid] |
| Frame-time variation | 12 ms degraded perceived smoothness, 4 ms much less | medium (search summary of an abstract; gaming) | [NVIDIA Research][nvidia] |

### Reduced motion by system

| System | Rule | Confidence | Source |
|---|---|---|---|
| Apple | fades in place of x/y/z transitions; tighter springs; less automatic and repetitive animation | high | [Apple HIG: Accessibility][hig-a11y] |
| Material 3 | subtle fades in place of slides and scales; decorative effects off | high-proxy | [M3: Applying transitions][m3-trans] |
| Atlassian | motion off, state changes instant; move focus and announce at the start of an animation | high | [Atlassian: Motion][atl], [Applying motion][atl-apply] |
| Fluent UI React v9 | same animation at 1 ms unless a `reducedMotion` variant is supplied | medium | [fluentui PR 33353 (mirror)][fl-pr], [@fluentui/react-motion diff][fl-diff] |
| Fluent 2 guidance | offer a no-motion setting; keep motion to the focused element | high | [Fluent 2: Motion][fl2] |
| Windows | `UISettings.AnimationsEnabled` is a boolean; minimum defined animation is an 83 ms linear fade | high | [Microsoft: UISettings.AnimationsEnabled][ms-uiset], [Motion in Windows 11][ms-w11] |
| Carbon | always provide a static alternative | high | [Carbon][carbon] |
| Spectrum 2 | motion over large areas must honour system settings | high | [Spectrum: Motion][spectrum] |
| Salesforce Kinetics | avoid blinking, repeated pulsing, parallax and long travel | high for the archived pages | [SLDS v1: Kinetics overview][slds-over], [SLDS v1: Kinetics][slds-move] |
| Polaris | no rule found | gap | none |

## Element by element

"Current" is read from the code and has not been observed in the running app for this document. The control files are in `src/PcTuner.App/Controls`. The launch entrance, heartbeat, settings panel, hover states and process ranking are not in the control files; they were read from `MainWindow.xaml.cs`, `MainWindow.xaml` and `ProcessRanker.cs`.

### How animations are started

`Motion.Animate` in `Motion.cs` is the common entry point. It does three things in order:

1. If motion is not active (Windows animation effects off, window minimised, mode Off, or mode WhileFocused and the window is not focused), or the draft has `Travel` off and the target is a transform, it sets the end value at once and runs the completion callback.
2. If the draft defines a spring for this kind of property, it starts or retargets a spring in `Springs.cs`. Opacity and anything marked `MotionKind.Effect` use the effect spring (damping 1); everything else uses the spatial spring. The duration argument only selects the stiffness: `Fast` or shorter picks the fast spring, anything longer than `Base` the slow one, otherwise the default. The easing argument is ignored.
3. Otherwise it starts a timed `DoubleAnimation` with the given easing (`Arrive` if none), using `HandoffBehavior.SnapshotAndReplace`, so it starts from the value on screen.

Four paths do not go through `Motion.Animate` and so run on timed curves in every draft, including Spring and Lively:

| Path | File | What it animates |
|---|---|---|
| Sparkline slide | `Sparkline.cs` | `DoubleAnimation` from one step to 0 over `Base` with `Move` |
| Per-thread bars | `CoreBars.cs` | one shared progress value 0 to 1 over `Base` with `Move` |
| Colour blends (severity, hover, focus) | `Tint.cs` | `ColorAnimation` over `Base` with `Move` |
| Heartbeat ring | `MainWindow.xaml.cs`, `Beat` | scale 1 to 2.8 and opacity 0.5 to 0 over `Pulse` |

Consequence: the Spring and Lively drafts test springs on numbers, meters, list rows, cards, swapped text, the launch entrance and the settings panel. They do not test springs on the per-thread bars, the sparklines, colour or the heartbeat. The Research draft has an effect spring only, so its meters and every opacity fade are springs while its positions, per-thread bars, sparklines and colour run on timed curves.

How the rules in the `Motion.cs` header hold up against the code and the evidence:

| Rule in `Motion.cs` | Holds in code? | Evidence |
|---|---|---|
| Everything moves together, briefly, then rests; nothing animates continuously | Partly. Rows and bars move together. The heartbeat runs for 700 ms of every second, and the staged entrance of a card takes `Fast` + `Slow` (600 ms in Instrument) | Principles 2, 3 and 12 |
| Arrivals decelerate; exits are never slower than entrances | Exits use `Fast` and entrances `Slow` in every draft, so exits are never slower. Arrivals decelerate in every draft except Still, whose `Arrive` is linear | Principle 5 |
| Every animation starts from what is on screen, so a change mid-transition bends the motion | Position: yes. Velocity: only where a spring is running. A timed curve restarts from the curve's own starting speed and runs its full duration again | Principle 6 |
| Values a person reads never overshoot | Yes for overshoot: effect springs are critically damped and no draft's timed curve leaves the 0 to 1 range. But the three headline numbers pass through values that were never measured | Principle 7 |
| Motion plays only while the window is focused, by default | Yes. The header records a measured cost of about 1% CPU and 10% of a GPU engine when animating in the background during a game. That figure is from the code comment, not from the notes | Principles 9 and 12 pull in opposite directions here; see "Finding cards" |
| Motion is off when Windows animation effects are off, and while minimised | Yes. `Reduced` is read once at start-up; nothing in the files read listens for the setting changing | Principle 11 |

### Changing numbers

**Approaches.**

- Count-up tween: interpolate the number itself. Odometer offers it as its subtler `count` mode (high) — [Odometer][odometer]. A tutorial suggests it for a few important statistics only (medium: search summary) — [dev.to tutorial][devto].
- Rolling digits: each digit spins, direction following the sign of the change; unchanged digits stay still (high) — [NumberFlow][numberflow], [Odometer][odometer]. SwiftUI ships a system equivalent (high) — [Apple: numericText][apple-numeric].
- Crossfade or slide the old value out (high) — [AG Grid][aggrid].
- Instant swap plus a highlight flash or a delta beside the value (high) — [AG Grid][aggrid]. NN/g describes short, subtle animation as a remedy for change blindness (high) — [NN/g, role of animation][nng-role].

**Evidence.** The once-per-second ceiling for values read exactly is high confidence — [NUREG-0700 Rev. 3, 1.4-3][nureg]. That a tween therefore makes a 1 Hz number unreadable while it runs, and that instant swap with a brief cue is the option that keeps every displayed value a real reading, are the note author's inferences (low). Rolling digits share the problem on the digits that change but keep the leading digits still (low). No study compares the four approaches (gap). Tabular figures are needed in all of them (high) — [MDN][mdn-fvn].

**Current.** `AnimatedNumber.cs` is a count-up tween: an internal `Shown` value animates to the new value over `Base` with `Move` as an effect (critically damped in the spring drafts), and the text is re-formatted on every frame. It sets tabular numeral alignment. With `CountNumbers` off (the Still and Research drafts) it swaps instantly. It is used for three headline figures: CPU total and GPU total, formatted as whole percentages, and memory used, formatted to one decimal. Every other number in the window, including all process-table cells, is a plain text block that swaps instantly with no cue.

**Does the evidence suggest a change?** Yes, at the notes' low confidence. The three headline numbers change every second and are the values most likely to be read exactly; a tween on them is the case the notes argue against. Because the formats are rounded, the number of in-between values painted is bounded by the size of the change: a move of one unit paints none and only delays the flip, a move of 30 paints up to 29 (derived here). Instant swap is the evidence-aligned behaviour. The Still draft has it bundled with removing all travel; the Research draft isolates it, with instant numbers beside meters that still glide. Neither adds the optional brief highlight the report's specification allows, so a changed number carries no cue. Whether tabular alignment takes effect depends on the font shipping tabular figures (medium) — [Go Make Things][gmt]; not checked for the app's font.

### Bar meters

**Approaches.** Animate the fill to the new value with a timed curve or a spring, or cut. The notes list no others.

**Evidence.** Animated grouped bars gave better change estimates than a static cut (high) — [Heer and Robertson 2007][heer]. A fill bar is the named example of real-time animation that has stood the test of use (high) — [Tversky et al. 2002][tversky]. A bar may move between samples because rate-of-change indicators are allowed 2 to 5 updates a second, and a critically damped spring suits a target that moves every second (low, notes' inference from [NUREG-0700][nureg]). The animation can stop once further movement is under a pixel: value range divided by pixel range (high) — [Android: DynamicAnimation][android-dyn]. Rescaling harms change estimation (high) — [Heer and Robertson 2007][heer].

**Current.** `Meter.cs` animates an internal `Shown` value over `Base` with `Move` as an effect, drawn directly with no layout pass. It is used for VRAM, commit, per-disk activity and the bar in each process row. Three of those are on a fixed 0 to 100 scale. The process-row bar is not: `ShowProcesses` sets it to 100 × the row's CPU divided by the highest CPU among the visible rows, so the scale changes every sample.

**Does the evidence suggest a change?**

- The fixed-scale meters agree with the evidence in every draft. In Spring, Lively and Research they run on the critically damped default effect spring (stiffness 1600), which is the report's recommendation for a meter; in the other drafts they run on a timed curve.
- The process-row bar disagrees. Every bar in the table changes length when the top process changes, even if its own CPU did not, and the animation then shows a rescale and a value change at once. That is the condition Heer and Robertson found hardest to read. Their result is high confidence; carrying it over to bars on a 1 Hz dashboard is the notes' inference (low), and spotting it in this code is a reading made here. Options the evidence supports: a fixed scale, or a scale that changes rarely and is staged before the values.
- The rest test in `Springs.cs` is relative to the journey, not to pixels, so a meter 78 pixels wide keeps requesting frames until it is within a thousandth of the change. Android's rule would stop once the remaining movement is under about a pixel (derived here; see "Spring engine and motion gating").

**Since changed (2026-11-21).** The process-row bar is drawn against `BarScale`, a stepped scale that changes rarely (see "What was decided"). On the development PC at the desktop the scale sat at 25% with the busiest process near 10%, so most rows showed the minimum dot: steadier, and less differentiated than before. A meter's rest test is still a thousandth of its journey, but the speed half of the test is looser, so it stops a few frames sooner.

### Per-thread bars

**Approaches and evidence.** The notes do not cover per-core displays specifically. The bar-meter evidence above applies, together with moving similar things together under one easing (Principle 3).

**Current.** `CoreBars.cs` keeps a "from" and a "to" array and one shared progress value. Each sample it snapshots the heights currently on screen as the new "from", sets the new "to", and restarts a timed animation of progress from 0 to 1 over `Base` with `Move`. All bars therefore move together on one curve. Bar colour is computed from the interpolated value, shading from blue to red between 80 and 95, so colour changes with height. The scale is fixed at 0 to 100.

**Does the evidence suggest a change?**

- Simultaneous movement on a fixed scale agrees with the evidence.
- It bypasses `Motion.Animate`, so it is on a timed curve in the Spring, Lively and Research drafts and still tweens in the Still draft (100 ms). The Research draft's spring-driven meters therefore do not include these bars. It is the busiest element on screen and the one that changes most each second, so it is the element where a critically damped spring would matter most if interruption ever occurs; at present the drafts cannot show that.
- It restarts from the on-screen heights but from zero progress, so the position is continuous and the velocity is not. With `Base` at 280 ms or less and samples a second apart this should rarely be visible (derived here).

### Sparklines

**Approaches.**

- Morph the path between old and new shapes. This pairs control points by index, so the line wiggles vertically instead of moving sideways (high) — [Bostock, Path Transitions][bostock-path].
- Slide: redraw with the new point just outside the right edge, translate left by one step, hide overflow with a clip. Easing must be linear so the scroll speed is constant (high) — [Bostock, Path Transitions][bostock-path]. Smoothie Charts positions points by wall-clock time on every frame and can render slightly in the past (high) — [Smoothie Charts source][smoothie].
- Redraw with no animation on each update. uPlot has no transitions and regards them as distractions (high) — [uPlot README][uplot]; its streaming demo just replaces the data (high) — [uPlot demo source][uplot-demo]. Grafana's UI package depends on uPlot (high for the dependency; low that the time-series panel uses it) — [grafana-ui package.json][grafana-ui].

**Evidence.** Sliding keeps every sample's identity and value, so all intermediate frames are valid graphics; a morph shows values that never existed (low, notes' inference from the congruence guideline). The choice between a continuous slide and a discrete redraw once a second is a cost trade: continuous needs a permanent animation loop (low). No perceptual study compares sliding and stepping for monitoring (gap). Fixed vertical scales are supported (high) — [Heer and Robertson 2007][heer]. Smoothie's per-frame scale easing is frame-rate dependent (low).

**Current.** `Sparkline.cs` is a stepped slide. Each sample it rebuilds the geometry once with the new point in place, sets a transform that puts the whole line one step to the right, and animates that transform back to zero over `Base` with `Move`. Old samples therefore start exactly where they were and the new point starts one step right of its final position, inside the 7-pixel head room, not hidden behind a clip. Then the line rests until the next sample. The vertical scale is fixed (`Maximum`, 100 unless set; no caller in the files read sets it). With `Travel` off or motion inactive it redraws in place with no slide.

**Does the evidence suggest a change?**

- No morph, object constancy kept, fixed scale, transform-only motion and no permanent loop all agree with the evidence.
- The slide is eased, where Bostock's rule is linear. His rule is for a continuous scroll; the app's slide is a short separate move once a second, which the notes do not evaluate. A stop-and-go scroll is a once-per-second pulse in speed. The step is 1/119 of the line's width, a few pixels at most, so the easing shape may not be visible at all (derived here). This is an open question to settle by looking, not a clear fault.
- The Still draft's discrete redraw is the uPlot approach.

### Ranked table rows

**Approaches.** FLIP: measure before and after, apply an inverse transform, animate it to zero, so only transform and opacity animate (high) — [Paul Lewis, FLIP][flip]. Library and platform packagings: Motion's layout animations, which are interruptible (high for the feature, medium for the vendor's comparison) — [Motion: layout animations][motion-layout]; Vue's TransitionGroup, which needs unique keys and leaving items taken out of flow (high) — [Vue: TransitionGroup][vue-tg]; the browser View Transitions API, which animates snapshots (high) — [MDN: View Transition API][mdn-vt], and cannot be interrupted according to Motion's comparison (medium) — [Motion: layout animations][motion-layout].

**Evidence.** Animated sorting beat a static cut for tracking; staging it helped only at the .10 level (high) — [Heer and Robertson 2007][heer]. Staggered starts did not help (medium: abstract only) — [Chevalier et al. 2014][chevalier]. Slow-in/slow-out gave the lowest tracking error (high) — [Dragicevic et al. 2011][dragicevic]. Occlusion harms tracking and tracking error rises with the number of moving elements (high) — [Heer and Robertson 2007][heer]. Hysteresis on the order is covered in Principle 8. With 1 Hz updates a reorder must finish or be smoothly retargetable within a second, which favours a spring-driven inverse transform (low, notes' inference).

**Current.**

- `AnimatedStack.cs` is a keyed FLIP-style panel. Every child is arranged at the top and positioned by a `TranslateTransform`; rows are keyed by process id. When a row's slot changes, its Y offset animates to the new position over `Base` with `Move`. All displaced rows start together with no stagger. A row moving up is raised above the rows it passes, and rows have an opaque background so the overtaking row covers the other cleanly.
- A new row is placed at its slot, starts 14 pixels to the right and transparent, and fades and slides in over `Slow`. If other rows had to move, it waits `Fast` first. A removed row keeps its place, slides 7 pixels right and fades over `Fast` with `Leave`, then is removed; the remaining rows close up at the same time.
- `ProcessRanker.cs` stabilises the order before the panel sees it: the sort key is an exponential average (35% weight on the newest sample), and a row overtakes the one above only when its smoothed value exceeds the other's by 20% plus 0.3 percentage points. Cells show the live value. Newcomers join below everything already ranked.

**Does the evidence suggest a change?**

- Keys, simultaneous movement, fade for enter and exit, and transform-only positioning agree with the evidence.
- The ranker implements two of the notes' four stabilisers (a margin and a smoothed key, with live values shown), which is what the low-confidence guidance recommends. It has no minimum dwell and no "hold for N samples" rule. Whether those are needed is a measurement question (see "Open questions").
- In the drafts without a spatial spring (Instrument, Windows, Research) a second reorder arriving mid-move restarts the curve from the on-screen position. With `Base` under 300 ms this is rare for data ticks. In Spring and Lively velocity carries over, which is the behaviour the evidence favours.
- In the Lively draft the row offset uses damping 0.6, so reordered rows overshoot their slot by about 9.5% of the distance travelled (derived here from the spring equation) and overlap their neighbours while they settle, for roughly 0.6 s. Occlusion is the thing the tracking evidence says to minimise, and Material itself advises against bouncy springs for common transitions (high-proxy) — [M3: Applying transitions][m3-trans].
- The `Move` curves in the Instrument and Windows drafts are weighted toward deceleration (the Windows one has no slow-in at all; both derived here from the control points), not the symmetric slow-in/slow-out the study tested. The Research draft uses the symmetric Fluent `curveEasyEase` (0.33, 0, 0.67, 1) for exactly this reason. The notes do not say whether the difference matters, and the report states that no source compares the two curves directly.

### Finding cards: entering, leaving, reordering, changing severity

**Approaches.** For entering and leaving: fade, fade with a short slide (Polaris appear keyframes), small scale-in (Atlassian), or a cut. For attention: a one-shot entrance, an anchored oscillation or marker blink, or flashing. For severity: a colour change, a position change, or both. For reordering: the same as table rows.

**Evidence.**

- Entering and exiting items fade; persisting ones move (high) — [Bostock, Object Constancy][bostock-const]. Entrance a little longer than exit (high) — [NN/g, animation duration][nng-duration]. Leaving items come out of the layout so the others can move (high) — [Vue: TransitionGroup][vue-tg].
- Simple staging is supported; the paper's advice of about a second per stage was for studied one-off transitions (high) — [Heer and Robertson 2007][heer].
- Motion is detected in the periphery far more reliably than colour, and travelling motion is the most distracting kind (high) — [Bartram et al. 2003][bartram].
- Severity changes are best shown by colour or opacity, which are not motion under WCAG and survive reduced motion (low, notes' inference; the WCAG definition is high) — [WCAG 2.3.3][wcag233]. Urgent alarms should use redundant codes, with the highest priority most prominent (high) — [NUREG-0700 Rev. 3, section 4.2.6.1][nureg].
- Colour and opacity easing is disputed: Lightning says linear, Material uses a critically damped spring, Atlassian an ease-out (high) — [SLDS v1: Kinetics][slds-move], [MDC-Android Motion.md][mdc], [Atlassian: Motion][atl]. The notes judge that the difference only shows on fades of 200 ms and longer (low).
- A chattering alert replays its entrance every time; apply deadband and delays to the condition first (low, notes' inference) — background in [exida][exida].

**Current.**

- Cards live in the same `AnimatedStack`, keyed by finding id, so entering, leaving and reordering behave exactly as table rows do: make room over `Base`, then the newcomer fades and slides 14 pixels in from the right over `Slow` after a `Fast` delay; leavers fade and slide 7 pixels right over `Fast`. In Instrument the staged entrance ends 600 ms after the sample (160 + 440); in Windows 500 ms; in Research about 420 ms (167 + 250).
- The order of cards is whatever the service sends. Whether that order, or the conditions behind each finding, have any hysteresis was not determined from the files read.
- Severity: the card's stripe and label colour are set through `Tint.Color`, which blends over `Base` with `Move` on a timed curve in every draft and switches instantly when motion is inactive. The label text swaps instantly. Nothing else marks an escalation.
- When the last card leaves, an "all clear" panel fades in over `Slow` after a `Fast` delay and its tick draws itself; when a card returns the panel fades out over `Fast`.
- A removed card is forgotten at once. If the same finding returns while its old element is still fading, a second element enters while the first leaves.
- Nothing flashes or loops on a card.

**Does the evidence suggest a change?**

- Fade plus a short slide in, quicker out, no looping attention effects and colour for severity all match the notes' attention ladder.
- The stages overlap: the newcomer starts at `Fast` while the others are still moving until `Base`. That is the "two sub-transitions squeezed into a short period" shape that hurt in one of Heer and Robertson's conditions, though their transitions were far longer and more complex. Unresolved; look at it in the app.
- The entrance slides sideways while reorders move vertically. Carbon says motion follows the grid and Atlassian says elements enter from their trigger (high) — [Carbon: Choreography][carbon-chor], [Atlassian: Applying motion][atl-apply]. A card has no trigger, so neither rule decides it.
- Default behaviour when the window is not focused: no motion at all, so a new or escalated finding appears as a silent change of colour and layout. That is the peripheral case, where colour cues were missed 25% of the time and motion cues under 2% (high) — [Bartram et al. 2003][bartram]. The focused-only default exists for a measured cost reason. The two pull against each other and the notes do not resolve it; a one-shot entrance for new findings only is the smallest motion the evidence would justify in the background.
- Escalation is colour-only even when focused. The notes' ladder accepts that, and NUREG's redundant-coding guideline suggests position as the second code. Whether escalations get noticed is an open question.
- Chatter is not guarded in the panel. If the service can emit a finding that clears and returns within a few samples, each return replays the entrance.

**Since changed (2026-11-21).** The stages no longer overlap: a newcomer waits `Base` when others must make room, so they have arrived before it starts (checked on a frame capture, `docs/motion/enter.png`). The severity colour blends over `Fast`. On chatter: the collector's rule engine does have hysteresis (a finding must hold for 3 samples to appear and be absent for 6 to clear), which this section's author could not see from the dashboard's files.

### Text that swaps

**Approaches.** Cut; crossfade; fade out then fade in; slide the old value away as the new one arrives (high) — [AG Grid][aggrid].

**Evidence.** Material says to fade old content out fully before fading new content in, and to keep any unavoidable crossfade short (high-proxy) — [M3: Applying transitions][m3-trans]. For unrelated content use a crossfade or a cut, not movement (high) — [Bostock, Object Constancy][bostock-const]. A pure crossfade is not motion under WCAG; one with a positional shift is (high) — [WCAG 2.3.3][wcag233]. The systems disagree on crossfading: Material avoids it, Apple recommends fades as the reduced-motion substitute, WinUI overlaps a fade-out with a slide-in (high-proxy and high) — [M3: Applying transitions][m3-trans], [Apple HIG: Accessibility][hig-a11y], [Microsoft: Motion in practice][ms-practice].

**Current.** `CrossfadeText.cs` holds two text blocks. The old line rises 6 pixels and fades over `Fast` with `Leave`; the new line starts 6 pixels low and fades and rises over `Base`, delayed by 0.6 × `Fast` so the two are barely visible together. It is used for the workload title, the workload detail line and the finding count, which change when the workload or the number of findings changes, not every second.

**Does the evidence suggest a change?** No for the timed and spring drafts: the sequencing follows Material's advice and the element changes rarely. One fault in the Still draft is covered under "Still draft: exits hop before they fade" below.

### Launch entrance

**Approaches and evidence.** The research notes do not cover launch entrances as such. The relevant published material is choreography:

- Carbon: 20 ms between staggered items, the sequence within 500 ms, order from static shell to dynamic data to data visualisations (high) — [Carbon: Choreography][carbon-chor].
- Fluent 2: short offsets, watch the total, drop stagger for very large groups (high) — [Fluent 2: Motion][fl2].
- Entrance durations: Windows 11 up to 333 ms (high) — [Microsoft: Motion in Windows 11][ms-w11]; Material emphasized decelerate 400 ms (high-proxy) — [M3][m3-apply]; about 500 ms starts to drag (high) — [NN/g, animation duration][nng-duration].
- Travel: Polaris moves one spacing step with a fade; Atlassian scales from 95% (high) — [polaris-tokens motion.ts][polaris], [Atlassian: Applying motion][atl-apply].
- The stagger study concerns tracking moving objects, which is not the task at launch (medium for the study) — [Chevalier et al. 2014][chevalier].

**Current.** `PlayEntrance` in `MainWindow.xaml.cs` runs once on load: seven parts (header, CPU, GPU, memory, disk, process and findings cards) each start transparent and 12 pixels low, then fade and rise over `Slow`, each delayed by its index × `Stagger`. Nothing plays if motion is inactive.

| Draft | Stagger | Offsets span | Each part | End to end |
|---|---|---|---|---|
| Instrument | 50 ms | 300 ms | 440 ms | 740 ms |
| Windows | 33 ms | 198 ms | 333 ms | 531 ms |
| Spring | 50 ms | 300 ms | spring, about 0.5 s to rest | about 0.8 s |
| Lively | 60 ms | 360 ms | spring, about 0.8 s to rest, overshooting | about 1.15 s |
| Still | 0 | 0 | 150 ms fade, no rise | 150 ms |
| Research | 20 ms | 120 ms | 250 ms rise; fade on a spring, about 0.27 s to rest | about 390 ms |

Spring figures are derived here from the spring equation and the rest thresholds in `Springs.cs`, not measured.

**Does the evidence suggest a change?** Outside the Research draft, the per-item delay is 1.65 to 3 times Carbon's 20 ms, the only published figure. The offsets fit inside Carbon's 500 ms cap in every draft; the whole sequence does so only in Still and Research (Windows misses by about 30 ms). Only the Research draft's stagger is traceable to a source in the notes (see "The six drafts"). Layout order with findings last is close to Carbon's stable-first order. This runs once per launch, so the cost of getting it wrong is small.

### Heartbeat pulse

**Approaches and evidence.** The notes do not cover liveness indicators directly. What they contain that bears on one:

- A pulse keyframe exists in Polaris (scale 0.85 to 2.5 while fading), with no stated duration or use (high) — [polaris-tokens motion.ts][polaris]. Material uses a subtle pulse on skeleton loaders (high-proxy) — [M3: Applying transitions][m3-trans].
- Peripheral vision picks up motion whether or not it carries meaning (high) — [NN/g, role of animation][nng-role]. A slow blink was detected 89% of the time by people busy with another task (high) — [Bartram et al. 2003][bartram]. That is an argument for reserving such a cue for things that need attention.
- Flashing is for urgent conditions and never for routine information (high) — [NUREG-0700 Rev. 3, 1.3.10-9][nureg]. Whether a soft fading ring counts as flashing in that sense is not settled by the notes.
- Avoid repeated pulsing (high for the archived page) — [SLDS v1: Kinetics][slds-move]; reduce repetitive animation under Reduce Motion (high) — [Apple HIG: Accessibility][hig-a11y].
- Auto-started motion lasting over five seconds needs a way to stop it (high) — [WCAG 2.2.2][wcag222]. A pulse at about 1 Hz is outside WCAG's definition of a flash (low, notes' inference).
- A looping pulse keeps the frame pipeline awake; duty cycle is the main cost lever (low, notes' inference).
- Do not rely on motion alone to say data is live (high) — [Apple HIG: Motion][hig-motion].

**Current.** `Beat` in `MainWindow.xaml.cs` runs at the end of every sample. A 6-pixel halo behind the live dot scales from 1 to 2.8 with `Arrive` easing and fades from 0.5 to 0 linearly, both over `Pulse`: 700 ms in every draft except Still, where it is 400 ms. It bypasses `Motion.Animate`, so it scales in the Still draft too and never uses a spring. It does not play when motion is inactive. The status line separately shows "Live" and the sample time as text, and the dot changes colour, so liveness has a static signal as well.

**Does the evidence suggest a change?** Yes; this is the clearest conflict between the code and its own rules.

- It animates for 70% of every second for as long as the window is focused. Every other per-sample transition ends within `Base` (280 ms or less), or within about a third of a second in the spring drafts (derived here). So the heartbeat alone sets the app's animation duty cycle at about 70%, against the header rule that things move briefly and then rest, and against the notes' reasoning that a 300 ms burst leaves 70% idle (low).
- It spends the most attention-getting channel on routine information once a second. It is small (about 17 pixels across at full size, far below the flashing-area figure) and slow enough not to be a flash (derived here), so this is a distraction and cost question, not a safety one.
- In the Still draft it is the largest motion left: apart from fades, only the meters and per-thread bars still move there, for 100 ms. That makes the draft less still than described.
- Options consistent with the evidence: shorten it to `Base` or less; play it only when samples resume after a gap; or rely on the static text and dot. None of these has been tried.
- The 700 ms value is not traceable to a source in the notes.

**Since changed (2026-11-21).** The first option was taken: `Pulse` equals `Base` in both remaining styles (250 ms in Research, 100 ms in Still), and in Still the ring fades at a fixed size instead of growing. A frame capture (`docs/motion/heartbeat.png`) shows the ring gone by about 200 ms. It still plays on every sample and still bypasses `Motion.Animate`.

### Settings panel and hover states

**Approaches and evidence.** Published pairs for a popup or panel: Atlassian popup 150 ms in with ease-out, 100 ms out with ease-in (medium for this row), modal 250 in and 200 out (medium) — [Atlassian: Applying motion][atl-apply]; Material standard 250 in, 200 out (high-proxy) — [M3][m3-apply]; WinUI expand 300, contract 150 (high) — [Microsoft: Motion in practice][ms-practice]. Leave the way it came, toward the trigger (high) — [Apple HIG: Motion][hig-motion], [Atlassian: Applying motion][atl-apply]. People should not have to wait for an animation before acting (high) — [Apple HIG: Motion][hig-motion]. Springs are favoured for anything the user can reverse mid-flight (low, notes' inference from Apple and Material). For hover and press: Atlassian 50 ms for list-item hover and 50 to 150 ms for interactions (high) — [Atlassian: Motion][atl]; Carbon 70 to 110 ms tokens and a 90 to 120 ms band for micro-interactions (high) — [Carbon][carbon]; about 100 ms for simple feedback (high) — [NN/g, animation duration][nng-duration].

**Current.** `SetSettingsOpen` in `MainWindow.xaml.cs`: opening fades the panel in and drops it 8 pixels into place over `Base` with `Arrive`; closing fades it and lifts it 8 pixels over `Fast` with `Leave`, then collapses the layer unless it was reopened meanwhile. Both go through `Motion.Animate`, so they are springs in the spring drafts. Hover and keyboard-focus backgrounds on the settings button and the option rows are set through `Tint.Color` and blend over `Base` (280 ms in Instrument, 250 ms in Windows, Spring, Lively and Research, 100 ms in Still) on a timed curve. The selected-option dot fades through `Tint.Opacity` over `Fast`.

**Does the evidence suggest a change?**

- The panel's timings, directions and enter/exit ratio sit inside the published ranges in every draft. No change suggested.
- This is the one place a user can interrupt a transition directly, by toggling quickly. It is the best place to compare the timed drafts with the spring drafts (see "The six drafts").
- Hover and focus backgrounds at 250 to 280 ms take roughly two to five times as long as the published hover and micro-interaction figures in the notes. The evidence suggests `Fast` or shorter for these, at high confidence for the published values.

**Since changed (2026-11-21).** Hover and focus backgrounds blend over `Fast`: 167 ms in Research, 83 ms in Still. In Research that is still just above the published 50 to 150 ms band.

### Spring engine and motion gating

**Evidence.** Closed-form evaluation is frame-rate independent and cannot blow up after a long frame (high for the formulation; the robustness comparison is the notes' inference, low) — [Ryan Juckett][juckett], [AndroidX SpringForce.java][ax-springforce-src]. Retargeting should keep value and velocity (high) — [AndroidX SpringAnimation.java][ax-springanim-src]. Android ties its rest thresholds to the smallest visible change (high) — [Android: DynamicAnimation][android-dyn]; that a dashboard's springs should do the same is the notes' inference (low). Material chooses spring speed by component size (high) — [MDC-Android Motion.md][mdc].

**Current.** `Springs.cs` solves the damped oscillator exactly for the elapsed time, supports critical and under-damped springs (damping is clamped to between 0.05 and 1), keeps value and velocity on retarget, treats stiffness as the square of angular frequency at unit mass, and unhooks from the frame event when nothing is moving. Rest is declared when distance is at or under 0.001 of the journey and speed at or under 0.01 of the journey per second.

**Does the evidence suggest a change?**

- Closed form, velocity carry-over and stopping the frame loop at rest all agree with the evidence.
- Rest thresholds: relative thresholds match React Spring's rule, but for short journeys they are far tighter than anything visible. A 14-pixel slide must come within 0.014 pixels, and a fade within 0.001 of opacity against Android's 1/256. The speed test is the stricter of the two for every spring in the drafts (derived here). The effect is extra frames at the tail of each animation, which is the part the duty-cycle argument cares about.
- Unit mass: feeding Material's stiffness numbers in as the square of angular frequency assumes unit mass, which the note author did not verify in the Compose source (low).
- Speed selection: the app maps leave, move and arrive to Material's fast, default and slow springs. Material's rule is by size, not by direction. The mapping is the app's own. In the Research draft `Base` and `Slow` are both 250 ms, so arrivals get the default spring and the slow stiffness is never used.
- Frame-rate cap: `Motion.LimitFrameRate` overrides the desired frame rate of timelines. The spring driver runs on the per-frame rendering event and is not a timeline, so the cap as written does not obviously apply to it (derived here; not verified). If so, cost comparisons between timed and spring drafts on a high-refresh display are not like for like.
- **Since changed (2026-11-21).** Rest is now absolute where the smallest visible step is known: 0.25 pixels for a translation and 1/256 for opacity, with the speed test set to that distance per 60 Hz frame. The final step snaps to the target, and the completion callback fires as before. Other properties keep the relative rule. With no spatial spring in either remaining style, the stiffness mapping above now only matters for fades and meters.
- Reduced motion: when Windows animation effects are off the app goes fully instant, colour and opacity included. That is the stricter, Atlassian-style reading and it matches the notes' suggestion for a boolean OS setting (low). The Still draft is the app's fade-only level, chosen by the user, not by a system setting.

### Still draft: exits hop before they fade

With `Travel` off, `Motion.Animate` sets a transform's end value at once. Entrances are unaffected, because they end at zero offset. Exits end at a non-zero offset, so the element jumps there and then fades in place:

| Exit | Jump | Then |
|---|---|---|
| Row or card leaving (`AnimatedStack.Dismiss`) | 7 pixels right | 83 ms fade |
| Old line of swapped text (`CrossfadeText.Swap`) | 6 pixels up | 83 ms fade |
| Settings panel closing | 8 pixels up | 83 ms fade |

This is read from the code, not observed. If it is visible it contradicts the draft's purpose and the fade-only substitution it is modelled on (high and high-proxy) — [Apple HIG: Accessibility][hig-a11y], [M3: Applying transitions][m3-trans].

### Disagreements, most useful first

| Where | Current | Evidence | Strength of the evidence |
|---|---|---|---|
| Heartbeat | 700 ms of motion every second in five drafts, 400 ms in Still; the Research draft does not change it | Brief then rest; do not spend motion on routine information | High for the attention findings; low for the duty-cycle cost |
| Headline numbers | Count through unmeasured values every second in four of the six drafts (not Still or Research) | Exact readouts change at most once a second | High for the guideline; low for applying it to tweens |
| Process-row bars | Rescaled to the current top process every sample, in every draft | Keep scales fixed; rescaling hurt in every condition | High for the study result; low for applying it to bars at 1 Hz |
| Hover and focus backgrounds | 250 to 280 ms in every draft except Still | 50 to 150 ms | High |
| Lively draft | Damping 0.6 at every speed; rows overshoot and overlap | Expressive tokens use 0.8 at default and slow; minimise occlusion | High for the token values |
| Timed drafts and velocity | A retarget restarts the curve | Springs keep velocity | High for the mechanism; no measured benefit |
| Per-thread bars, sparklines, colour, heartbeat | Bypass the spring path | The Spring, Lively and Research drafts cannot put them on springs | Read from code |
| Spring rest thresholds | Relative to the journey | Tie to the smallest visible change | High for what Android does; low for applying it here |
| Still draft exits | Jump, then fade | Fade only | Read from code |
| Unfocused window | New findings appear with no motion | Motion is the reliable peripheral cue | High for the study result; applying it to this app is derived here, and it is in tension with the measured background cost |
| Launch stagger | 33 to 60 ms per item, except Research (20 ms) and Still (none) | 20 ms, sequence within 500 ms | High, one system only |

**Where each row stands since 2026-11-21.**

| Row | Status |
|---|---|
| Heartbeat | Shortened to `Base`. Still plays every sample |
| Headline numbers | Settled by the choice of Research: no remaining style counts |
| Process-row bars | Stepped scale that changes rarely (`BarScale.cs`) |
| Hover and focus backgrounds | 167 ms in Research, 83 ms in Still |
| Lively draft | Removed |
| Timed drafts and velocity | Open. Research reorders on a timed curve, so a second reorder mid-move restarts it |
| Per-thread bars, sparklines, colour, heartbeat | Open. They still bypass the spring path |
| Spring rest thresholds | Absolute for positions and opacity |
| Still draft exits | Fixed: leaving items go at once, text and the settings panel only fade |
| Unfocused window | Open |
| Launch stagger | Settled: 20 ms in Research, none in Still |

## The six drafts

**Since changed (2026-11-21).** Only Research and Still are still defined in `src/PcTuner.App/MotionProfile.cs`. The other four rows are the record of what was compared. In the code, Research's `Pulse` is now 250 ms, and Still's is 100 ms with its heartbeat fading at a fixed size.

As compared, the drafts were chosen in settings under "Motion style". Unless a row says otherwise, `Pulse` was 700 ms and `Stagger` 50 ms.

| Draft | Values in the code | Where the values come from | Hypothesis it tests | What to look for in the running app |
|---|---|---|---|---|
| Instrument | 160 / 280 / 440 ms. Arrive and Move (0.2, 0, 0, 1); Leave (0.4, 0, 1, 1). No springs | The curve is Material 3's standard on-screen easing (high) — [MDC-Android Motion.md][mdc]. The durations and the Leave curve are not traceable in the notes | One soft curve and unhurried timing read as calm and exact | Whether a new finding's 600 ms staged entrance feels late. Whether the headline numbers can be read while they count. Hover lag on the settings button and options. This is the baseline for every other comparison |
| Windows | 167 / 250 / 333 ms. Arrive (0, 0, 0, 1); Move (0.55, 0.55, 0, 1); Leave (0, 0, 0, 1). Stagger 33 ms. No springs | Windows 11's property table: Direct Entrance, Point to Point, Direct Exit, and its timing column (high) — [Microsoft: Motion in Windows 11][ms-w11]. The stagger is not traceable | Matching the host OS makes the app feel native, and shorter, sharper motion suits a tool | Reorders: the Point to Point curve has no slow-in, so check whether a row's start reads as a jump. Exits: a decelerating exit with a fade, against Instrument's accelerating one. Whether the faster ladder leaves more of each second at rest |
| Spring | Spatial spring damping 0.9, stiffness 1400 / 700 / 300. Effect spring damping 1, stiffness 3800 / 1600 / 800. Fallback 150 / 250 / 400 ms with (0.2, 0, 0, 1) and Leave (0.3, 0, 1, 1) | Material 3 standard-scheme spring tokens (high) — [AndroidX StandardMotionTokens.kt][ax-std]. Fallback curves are Material 3 standard and standard accelerate (high) — [MDC-Android Motion.md][mdc] | Velocity continuity matters: motion interrupted by new data or by the user flows on instead of restarting, with no visible bounce | Data ticks rarely interrupt, because transitions end well inside a second. Provoke it: toggle settings open and closed quickly; watch a finding arrive while rows are still moving; watch a process row that moves on two consecutive samples. Do the same in Instrument and compare. Remember what this draft cannot show: per-thread bars, sparklines, colour and the heartbeat stay on timed curves |
| Lively | Spatial spring damping 0.6, stiffness 800 / 380 / 200. Effect spring as in Spring. Stagger 60 ms. Fallback as in Spring | Stiffnesses are Material 3 expressive-scheme tokens (high) — [AndroidX ExpressiveMotionTokens.kt][ax-exp]. The damping is the expressive fast token's 0.6 applied at all three speeds; the source uses 0.8 for default and slow. The stagger is not traceable | Visible overshoot adds character without harming legibility, as long as numbers and meters stay critically damped | Overshoot scales with distance, so it shows on reorders, not entrances: about 2 pixels on a one-slot row swap, 11 pixels on a five-slot move, about 1 pixel on a 14-pixel entrance (derived here). Look for rows overlapping neighbours while they settle, and for motion still running when the next sample lands (about 0.8 s to rest at the slow speed) |
| Still | 83 / 100 / 150 ms. Arrive and Leave linear; Move (0, 0, 0, 1). Pulse 400 ms. Stagger 0. `Travel` off, `CountNumbers` off. No springs | The 83 ms linear fade is Windows 11's "Bare Minimum" (high) — [Microsoft: Motion in Windows 11][ms-w11]. Fades in place of travel is the Apple (high) and Material (high-proxy) reduced-motion rule — [Apple HIG: Accessibility][hig-a11y], [M3: Applying transitions][m3-trans]. The 100, 150 and 400 ms values are not tied to one source | A monitoring tool needs no travel: instant positions and numbers, with short fades, are calmer, cheaper and no harder to follow | Whether you can still tell which row went where when ranks change; the tracking evidence favours animation over a cut. Whether instant headline numbers are easier to read. Meters and per-thread bars still tween (100 ms) and the heartbeat still scales. Check for the exit hop described above |
| Research | 167 / 250 / 250 ms. Arrive (0, 0, 0, 1); Move (0.33, 0, 0.67, 1); Leave (0, 0, 0, 1). Stagger 20 ms. Effect spring damping 1, stiffness 3800 / 1600 / 800; no spatial spring. `CountNumbers` off | The report's "A motion specification for PcTuner", which is the report's own synthesis. Its parts: Windows 11 entrance curve, 250 ms entrance and 167 ms exit (high) — [Microsoft: Motion in Windows 11][ms-w11]; Fluent `curveEasyEase` as a symmetric curve (high for the value) — [fluentui curves.ts][fl-curve]; Carbon's 20 ms stagger (high) — [Carbon: Choreography][carbon-chor]; Material effects springs (high) — [AndroidX StandardMotionTokens.kt][ax-std]; instant numbers from the once-a-second guideline (high) — [NUREG-0700 Rev. 3, 1.4-3][nureg], applied to tweens by inference (low) | Putting the studies ahead of any one design system gives the most legible dashboard: numbers that are always real readings, meters that glide without overshoot, rows that start and finish slowly | Against Windows, which differs mainly in the Move curve, the numbers and the meters: do rows that ease in as well as out track better than rows that start at speed, or just feel slower? Are the headline numbers easier to read at a glance, and is a change still noticed with no cue? Entrance fades run on a spring and the slide on a 250 ms curve, so check they do not visibly finish apart. What this draft leaves as it was: the heartbeat, the rescaled process bars, hover timing, and timed curves on per-thread bars and sparklines |

### Traceability of each value

| Value | Status against the notes |
|---|---|
| Instrument 160, 280, 440 ms | Not traceable. 160 ms coincides with one Spectrum step; 280 and 440 are on no ladder recorded in the notes |
| Instrument Arrive and Move (0.2, 0, 0, 1) | Material 3 `motionEasingStandardInterpolator`, whose stated use is animation that begins and ends on screen. Material's entering curve is a different one, (0, 0, 0, 1). The same four numbers are also the legacy Atlassian `easeOut` (high) — [MDC-Android Motion.md][mdc], [curves.js][atl-curve] |
| Instrument Leave (0.4, 0, 1, 1) | Not traceable. The nearest recorded curves are Polaris `motion-ease-in` (0.42, 0, 1, 1) and Material standard accelerate (0.3, 0, 1, 1) |
| `Pulse` 700 ms and 400 ms | Not traceable |
| `Stagger` 50, 33, 60 ms (every draft except Research and Still) | Not traceable. The only published figure is Carbon's 20 ms (high) — [Carbon: Choreography][carbon-chor]. 33 ms is two frames at 60 Hz (derived here) |
| Windows 167, 250, 333 ms and its three curves | Traceable, high — [Microsoft: Motion in Windows 11][ms-w11]. Using (0, 0, 0, 1) for exits follows the Windows 11 table and contradicts Microsoft's timing-and-easing page, which gives (1, 0, 1, 1) — [Microsoft: Timing and easing][ms-timing] |
| Spring stiffness and damping | Traceable, high — [AndroidX StandardMotionTokens.kt][ax-std]. Applying them as angular frequency squared assumes unit mass, unverified (low). Only phone-default values were verified (gap) |
| Spring and Lively fallback 150, 250, 400 ms | They coincide with Material `motionDurationShort3`, `Medium1` and `Medium4` and with Fluent `durationFast`, `Gentle` and `Slower`; the code does not say which was intended. Under springs they only select the stiffness and time the four bypass paths |
| Lively stiffness | Traceable, high — [AndroidX ExpressiveMotionTokens.kt][ax-exp] |
| Lively damping 0.6 at default and slow | Departs from the source (0.8). In Apple's terms 0.6 is a bounce of about 0.4 (low, notes' conversion), the level Apple says is likely too much for UI (high) — [WWDC23][wwdc23] |
| Mapping leave, move, arrive to fast, default, slow springs | The app's own. Material selects speed by component size (high) — [MDC-Android Motion.md][mdc] |
| Still 83 ms linear | Traceable, high — [Microsoft: Motion in Windows 11][ms-w11] |
| Research 167 and 250 ms, Arrive and Leave (0, 0, 0, 1) | Traceable, high — [Microsoft: Motion in Windows 11][ms-w11]. `Slow` is 250 ms, one step below the Windows draft's 333 ms; both are in the table's entrance timings |
| Research Move (0.33, 0, 0.67, 1) | The value is Fluent `curveEasyEase` (high) — [fluentui curves.ts][fl-curve]. Choosing it for reorders is the report's decision, resting on the slow-in/slow-out result (high) — [Dragicevic et al. 2011][dragicevic]. Fluent publishes no rule for when to use this token (gap), and the report says no source compares it with the Windows curve |
| Research `Stagger` 20 ms | Traceable, high — [Carbon: Choreography][carbon-chor] |
| Research effect spring | Traceable, high — [AndroidX StandardMotionTokens.kt][ax-std], with the same unit-mass assumption as Spring (low) |
| Research `CountNumbers` off | The guideline is high — [NUREG-0700 Rev. 3, 1.4-3][nureg]. Reading it as "no count-up tween" is the notes' inference (low) |
| Research `Pulse` 700 ms | The default, unchanged. Not traceable, and not part of the report's specification |
| Still as "what the design systems prescribe for reduced motion" (code comment) | True of Apple and Material. Atlassian and Fluent UI React go instant instead (high; medium for Fluent UI React) — [Atlassian: Motion][atl], [fluentui PR 33353 (mirror)][fl-pr] |

The comment at the top of `MotionProfile.cs` says each draft is taken from a published design system and not tuned by eye. On the notes' evidence that is fully true of Windows, true of Spring's and Lively's spring numbers apart from Lively's damping, and true of Instrument only for its main curve. Research is the exception by design: every value is published somewhere, but the combination is the report's.

### How long the springs run

Computed here from the exact spring solution and the rest thresholds in `Springs.cs`, for a move starting at rest. Not measured in the app. "Perceptual duration" is the notes' low-confidence conversion from "Reference values".

| Spring | Damping, stiffness | Used for | Time to rest | Overshoot | Perceptual duration |
|---|---|---|---|---|---|
| Spring fast spatial | 0.9, 1400 | exits | about 0.27 s | about 0.2% | 0.17 s |
| Spring default spatial | 0.9, 700 | reorders, settings open | about 0.36 s | about 0.2% | 0.24 s |
| Spring slow spatial | 0.9, 300 | entrances | about 0.49 s | about 0.2% | 0.36 s |
| Lively fast spatial | 0.6, 800 | exits | about 0.4 to 0.5 s | about 9.5% | 0.22 s |
| Lively default spatial | 0.6, 380 | reorders, settings open | about 0.58 s | about 9.5% | 0.32 s |
| Lively slow spatial | 0.6, 200 | entrances | about 0.79 s | about 9.5% | 0.44 s |
| Effect fast (Spring, Lively, Research) | 1.0, 3800 | fades out | about 0.18 s | none | 0.10 s |
| Effect default (Spring, Lively, Research) | 1.0, 1600 | meters; counting numbers in Spring and Lively; every fade in in Research | about 0.27 s | none | 0.16 s |
| Effect slow (Spring, Lively only) | 1.0, 800 | fades in over `Slow` | about 0.36 s | none | 0.22 s |

For comparison, a damping ratio of 0.8, the expressive source value, overshoots by about 1.5% (derived here). Apple's warning that settling time is not the same as perceptual duration applies to every row (high) — [WWDC23][wwdc23].

### The Research draft against the specification it encodes

A draft can only change durations, curves, springs and two switches. Several rows of the report's specification need code changes outside `MotionProfile.cs`, so choosing this draft does not deliver them. Read from the code; not observed running.

| Specification row | In the Research draft? |
|---|---|
| Numbers swap instantly, tabular figures | Yes. The optional background highlight is not implemented |
| Meter on a critically damped spring | Yes for `Meter` (stiffness 1600). Not for per-thread bars, which stay on a 250 ms timed curve |
| Meter on a fixed scale | Not for the process-row bars, which are still rescaled to the top process each sample |
| Spring stops at sub-pixel distance | No. Rest thresholds are still relative to the journey |
| Sparkline redraws, or slides linearly behind a clip | No. It still makes an eased step, now on the symmetric curve, with the new point visible in the head room |
| Rows reorder together over 250 to 333 ms on a symmetric curve | Yes: 250 ms on (0.33, 0, 0.67, 1). The alternative the specification allows, a damping-1 spring, is not used, so a reorder interrupted mid-move restarts its curve |
| Deadband plus dwell before a reorder | Deadband and smoothing, yes, in `ProcessRanker.cs` for every draft. No dwell |
| Entering: fade plus short slide, 250 ms, (0, 0, 0, 1) | Yes for the slide. The fade is on the effect spring, about 0.27 s to rest (derived here). A newcomer still waits 167 ms when others must move first |
| Leaving: 167 ms with a fade | Yes for the slide; the fade is on the fast effect spring, about 0.18 s to rest (derived here) |
| First load: 20 ms stagger, within 500 ms | Yes: about 390 ms end to end (derived here) |
| Severity change: colour or opacity only, 83 to 167 ms | Colour only, yes. The blend takes `Base`, 250 ms, in `Tint.cs` |
| Unacknowledged critical alert: small blinking marker or slow anchored pulse, stops on acknowledge | Not implemented in any draft; the files read have no acknowledge action |
| Duty cycle: animate briefly, then request no frames | Not while the heartbeat runs 700 ms of every second |

**Since changed (2026-11-21).** Five of these rows moved:

- **Fixed scale:** the process-row bars use a stepped scale that changes rarely. It is not fixed; see "What was decided" for why.
- **Sub-pixel stop:** yes for positions and opacity. A meter still settles relative to its journey.
- **Entering:** a newcomer that needs room now waits 250 ms, not 167 ms.
- **Severity change:** the blend takes `Fast`, 167 ms, the top of the specified range.
- **Duty cycle:** the heartbeat is 250 ms, so a sample's motion ends within about a quarter of a second, or half a second when a finding enters. That springs stop requesting frames at rest is still read from the code, not measured in the running app.

Unchanged: per-thread bars on a timed curve, the eased sparkline step, no dwell, no highlight on a changed number, no marker for an unacknowledged alert.

### Comparing drafts fairly

- In the default mode nothing animates unless the window is focused. Compare drafts with the window focused, or set motion to Always.
- The frame-rate cap may apply to timed drafts and not to spring drafts (see "Spring engine and motion gating"), so cost comparisons need the cap off or verified.
- The heartbeat is the longest per-sample animation in every draft (700 ms, or 400 ms in Still against fades of 150 ms or less), so differences in time spent animating between drafts will be small until it is shortened or excluded.
- Research and Windows share their entrance and exit curves and their 167 and 250 ms steps. Comparing those two isolates the Move curve, instant numbers, spring-driven meters and fades, the shorter entrance and the shorter stagger.

## Open questions

### What the research could not answer

These are the gaps the two notes declare. None was filled from general knowledge.

Live data and transitions:

- No controlled study compares animated and static updates for continuous monitoring at about 1 Hz (vigilance, anomaly detection).
- No study gives an optimal transition duration as a fraction of the update interval.
- The full text of Chevalier et al. 2014 could not be fetched; participant counts, durations and effect sizes are not recorded.
- Dwell time between stages of a staged transition needs more study, by the paper's own account.
- No usability study compares count-up, rolling digits, crossfade and flash for reading accuracy or speed.
- No source states directly that in-between values of a tween are unreadable; it is inferred from NUREG-0700 guideline 1.4-3.
- NumberFlow's default timings and Odometer's default duration were not stated on the pages fetched. No NN/g or Material guidance specific to animated numerals was found.
- No perceptual study compares sliding and stepping time series for monitoring accuracy.
- How Grafana's time series panel renders streamed frames was not determined. Smoothie's tutorial text on choosing the delay was not fetched.
- No HCI study was found on rank-jitter suppression in live leaderboards or sorted tables.
- The Motion documentation page fetched did not name FLIP or mention a `layoutDependency` option.

Springs:

- No source gives a quantitative comparison of springs and easing, such as user-testing data.
- Compose's exact retargeting behaviour was not read from the Android developer documentation; its numeric constants and `visibilityThreshold` default were not shown on the page fetched.
- Whether Fluent UI or WinUI plans a spring token set is not stated anywhere fetched.
- Numeric values of SwiftUI's `.smooth`, `.snappy` and `.bouncy` presets, and the default durations of its ease curves, were not found. The mapping between Apple's two parameterisations is inferred from the conversion formulas.
- React Spring: the config documentation returned only an overview, and the file that decides what happens to velocity on a target change was not read.
- Motion: raw source paths returned 404, so figures come from npm builds whose version was not recorded; the documentation page disagrees with the build on stiffness, bounce and rest thresholds; the list of keys it treats as transforms was not confirmed.
- Material's per-form-factor spring values rendered as placeholders; only phone defaults were verified. Unit mass in Material's tokens was assumed, not verified.

Performance and perception:

- No measurement in watts or battery percentage was found for continuous UI animation against an idle display.
- No study of frame-pacing perception specific to UI or dashboards was found; the evidence is from games.
- Miller (1968) and Card et al. (1991) were cited through NN/g and not read. Pratt et al. (2010), cited by NN/g, was not read.

Alerts, flashing and accessibility:

- ISA-18.2, ISA-101.01, IEC 62682 and EEMUA 191 are paid documents and were not read; everything attributed to them is from vendor or consultancy summaries. Deadband and delay figures are secondary and one conflicts. The ISA post on chattering alarms returned 403.
- No controlled study was found on alarm fatigue caused specifically by animated alerts in software dashboards.
- The two W3C pages on flashing area appear inconsistent, and this was not resolved.
- WCAG's Understanding pages gave no prevalence figures for vestibular disorders.

Design-system specifications:

- `m3.material.io` pages return only a title to a direct fetch and were read through a proxy; the spring table was empty even there, so spring numbers come from the Android repositories. The `md.sys.motion.*` token spellings, shared-axis slide distances and fade-through timings were not read. One note records that Material's duration tokens were not fetched from the site; the other recovered them from the Android repository.
- Fluent 2: no published rule maps each curve or duration token to a use. The default delay of Fluent UI React's `Stagger` could not be found. The 1 ms reduced-motion default was not confirmed in the source file.
- Polaris: the documentation site could not be read; there are no usage rules for the duration tokens in the source file and no reduced-motion rule was found.
- Atlassian: bezier values are not printed beside the token names `motion.easing.out.bold`, `in.practical` and `inout.bold`.
- Salesforce: no SLDS 2 motion-token page was found; everything is from the SLDS 1 archive, and its "Accessible Kinetics" page was not fetched.
- Spectrum: the current page carries no numbers, the Spectrum 1 guidance mapping steps to uses could not be reached, and no reliable primary statement of Spectrum 2 values was found.
- No system publishes a formula for duration as a function of distance; the algorithm behind Carbon's generator tool was not fetched. No stagger interval was found for Material 3, Apple, Atlassian, Polaris, Salesforce or Spectrum.
- No Microsoft page says what a Windows desktop app should substitute when system animations are off. The WPF setting `SystemParameters.ClientAreaAnimation` was not researched. Carbon's component-level reduced-motion behaviour was not verified in source.
- The vendors' reasons for differing scale tops are not given. The list of disagreements between systems is limited to what was readable, so Polaris's, Spectrum's and SLDS 2's positions may be understated.
- The limit on WPF `KeySpline` control points is from the note author's general knowledge, not from a fetched source.

### What to measure in the app

Cost:

1. Frames drawn per second and CPU and GPU use over a steady minute, per draft, window focused. Repeat with the heartbeat disabled. This turns the duty-cycle reasoning into a number. `Springs.ActiveCount` already reports how many springs are running.
2. Whether the frame-rate cap reaches the spring driver: count frame callbacks on a high-refresh display with the cap set.
3. Actual time to rest of each spring against the computed table, and the frames saved by pixel-based rest thresholds.
4. Worst frame times during the once-a-second update, not the average, since consistency is what the frame-pacing study found to matter.

Interruption:

5. How often a new target arrives while an animation on the same property is still running, per draft and per element. If this is near zero for data ticks, the case for springs rests on user-driven interruptions and on feel.
6. Side-by-side capture of a rapid settings toggle and of two reorders in consecutive samples, Instrument against Spring.

Stability:

7. Process-table reorders per minute under typical loads, and how often a pair of rows swaps back within a few seconds. This decides whether the ranker needs a dwell or hold rule.
8. How often a finding leaves and returns within a few samples, and how often severity flips. This decides whether findings need a deadband or delay before they reach the panel.

Legibility and attention:

9. Headline numbers: count-up against instant swap. Ask people to read a value at a glance, or log how many distinct values are painted per second.
10. Process-row bars: relative scale against a fixed scale. Can a viewer tell whether one process's CPU rose?
11. Time to notice a new finding and a severity change with the window unfocused, with no motion (the default) and with a one-shot entrance only.
12. Whether the heartbeat is noticed, and whether it distracts, at 700 ms, at `Base`, and removed.
13. Whether the Still draft's exit hop is visible, and whether a cut reorder in Still loses track of rows.
14. Whether the sparkline's eased step is distinguishable from a linear step or no slide at these step sizes.
15. Reorders on the symmetric curve (Research) against the Windows Point to Point curve at the same 250 ms: which lets a viewer say where a row went. No source compares them.
16. Hover backgrounds at `Base` against `Fast`.

Correctness:

17. Whether the app's font renders tabular figures, so digits do not shift.
18. Whether changing the Windows animation setting while the app runs takes effect.
19. Whether `CubicBezierEase` behaves with control values outside 0 to 1, before any of Material's spring stand-in curves are used.

## Sources

Every link cited above, grouped by kind. How each was read is in the confidence tags where it is cited.

Internal documents (no links; paths from the repository root):

- `research_notes/PcTuner motion features and faults/design_system_motion_specs.md`
- `research_notes/PcTuner motion features and faults/dashboard_animation_practice.md`
- `reports/PcTuner motion features and faults.md`, section "A motion specification for PcTuner"

Design-system documentation:

- [M3: Applying easing and duration][m3-apply] (via reader proxy)
- [M3: Motion, how it works][m3-how] (via reader proxy)
- [M3: Motion specs][m3-specs] (via reader proxy)
- [M3: Applying transitions][m3-trans] (via reader proxy)
- [Fluent 2: Motion][fl2]
- [Microsoft Learn: Timing and easing][ms-timing]
- [Microsoft Learn: Motion in Windows 11][ms-w11]
- [Microsoft Learn: Motion in practice][ms-practice]
- [Microsoft Learn: Spring animations][ms-spring]
- [Microsoft Learn: UISettings.AnimationsEnabled][ms-uiset]
- [Apple HIG: Motion][hig-motion]
- [Apple HIG: Accessibility][hig-a11y]
- [SwiftUI: Animation][sw-animation]
- [SwiftUI: Spring][sw-springtype]
- [SwiftUI: spring(duration:bounce:blendDuration:)][sw-spring]
- [SwiftUI: spring(response:dampingFraction:blendDuration:)][sw-spring-legacy]
- [SwiftUI: interactiveSpring(response:dampingFraction:blendDuration:)][sw-interactive]
- [Apple: ContentTransition.numericText][apple-numeric]
- [WWDC23: Animate with springs][wwdc23]
- [WWDC18: Designing Fluid Interfaces][wwdc18]
- [Carbon: Motion overview][carbon]
- [Carbon: Choreography][carbon-chor]
- [Atlassian: Motion][atl]
- [Atlassian: Applying motion][atl-apply]
- [SLDS v1: Kinetics, making things move][slds-move] (archive)
- [SLDS v1: Implementing Kinetics][slds-impl] (archive)
- [SLDS v1: Kinetics overview][slds-over] (archive)
- [SLDS v1: Design tokens][slds-tokens] (archive)
- [Spectrum: Motion][spectrum]

Design-system token and source files:

- [MDC-Android Motion.md][mdc]
- [AndroidX StandardMotionTokens.kt][ax-std]
- [AndroidX ExpressiveMotionTokens.kt][ax-exp]
- [fluentui durations.ts][fl-dur]
- [fluentui curves.ts][fl-curve]
- [fluentui PR 33353 (mirror)][fl-pr]
- [@fluentui/react-motion 9.6.7 diff][fl-diff]
- [polaris-tokens motion.ts][polaris]
- [@atlaskit/motion durations.js][atl-dur]
- [@atlaskit/motion curves.js][atl-curve]
- [@spectrum-css/tokens global-vars.css][sp-tokens]
- [@spectrum-css/vars spectrum-global.css][sp-vars]

Research papers:

- [Tversky, Morrison and Betrancourt 2002, "Animation: can it facilitate?"][tversky]
- [Heer and Robertson 2007, "Animated Transitions in Statistical Data Graphics"][heer]
- [Robertson et al. 2008, "Effectiveness of Animation in Trend Visualization"][robertson]
- [Dragicevic et al. 2011, "Temporal Distortion for Animated Transitions"][dragicevic]
- [Chevalier, Dragicevic and Franconeri 2014, HAL record][chevalier] (abstract only)
- [Bartram, Ware and Calvert 2003, "Moticons: detection, distraction and task"][bartram]
- [Liu, Claypool et al. 2023, frame-time variation study][liu]
- [NVIDIA Research 2024, variable frame timing][nvidia] (abstract summary only)

Human-factors and accessibility standards:

- [NUREG-0700 Rev. 3, Human-System Interface Design Review Guidelines][nureg]
- [W3C: Understanding SC 2.3.1, three flashes or below threshold][wcag231]
- [W3C: Technique G176][g176]
- [W3C: Understanding SC 2.2.2, pause, stop, hide][wcag222]
- [W3C: Understanding SC 2.3.3, animation from interactions][wcag233]

Alarm-management and ranking, secondary sources:

- [exida: Why should I use an alarm deadband?][exida]
- [Hexagon: Fixing chattering and fleeting alarms][hexagon]
- [Emerson: alarm management white paper][emerson]
- [Control.com: Going Gray][controlcom]
- [Tatsoft: ISA-101 HMI compliance how-to][tatsoft]
- [Discourse Meta: thread on tied ranks][discourse]
- [Hello Interview: real-time leaderboard][hello]

Practitioner essays and guidance:

- [Bostock: Object Constancy][bostock-const]
- [Bostock: Path Transitions][bostock-path]
- [Paul Lewis: FLIP Your Animations][flip]
- [Ryan Juckett: Damped Springs][juckett]
- [NN/g: Executing UX Animations, duration and motion characteristics][nng-duration]
- [NN/g: The Role of Animation and Motion in UX][nng-role]
- [NN/g: Response Times, the 3 important limits][nng-response]
- [web.dev: RAIL][rail]
- [web.dev: animations guide][webdev-anim]
- [web.dev: prefers-reduced-motion][webdev-prm]
- [Go Make Things: preventing layout shift with numbers][gmt]
- [dev.to: animated number counter tutorial][devto]

Library and platform documentation and source:

- [MDN: font-variant-numeric][mdn-fvn]
- [MDN: View Transition API][mdn-vt]
- [NumberFlow documentation][numberflow]
- [Odometer documentation][odometer]
- [AG Grid: flashing cells and change renderers][aggrid]
- [Smoothie Charts source][smoothie]
- [uPlot README][uplot]
- [uPlot stream-data demo source][uplot-demo]
- [grafana-ui package.json][grafana-ui]
- [Motion: layout animations][motion-layout]
- [Motion: transitions][motion-trans]
- [motion-dom spring generator, npm build][motion-dom]
- [framer-motion default-transitions, npm build][fm-defaults]
- [Vue: TransitionGroup][vue-tg]
- [react-spring constants.ts][rs-const]
- [react-spring AnimationConfig.ts][rs-config]
- [react-spring SpringValue.ts][rs-value]
- [Android: DynamicAnimation reference][android-dyn]
- [Android: SpringForce reference][android-springforce]
- [Android: customize animations (Compose)][android-customize]
- [AndroidX SpringForce.java source][ax-springforce-src]
- [AndroidX SpringAnimation.java source][ax-springanim-src]

[m3-apply]: https://m3.material.io/styles/motion/easing-and-duration/applying-easing-and-duration
[m3-how]: https://m3.material.io/styles/motion/overview/how-it-works
[m3-specs]: https://m3.material.io/styles/motion/overview/specs
[m3-trans]: https://m3.material.io/styles/motion/transitions/applying-transitions
[fl2]: https://fluent2.microsoft.design/motion
[ms-timing]: https://learn.microsoft.com/en-us/windows/apps/design/motion/timing-and-easing
[ms-w11]: https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/motion
[ms-practice]: https://learn.microsoft.com/en-us/windows/apps/design/motion/motion-in-practice
[ms-spring]: https://learn.microsoft.com/en-us/windows/uwp/composition/spring-animations
[ms-uiset]: https://learn.microsoft.com/en-us/uwp/api/windows.ui.viewmanagement.uisettings.animationsenabled
[hig-motion]: https://developer.apple.com/design/human-interface-guidelines/motion
[hig-a11y]: https://developer.apple.com/design/human-interface-guidelines/accessibility
[sw-animation]: https://developer.apple.com/documentation/swiftui/animation
[sw-springtype]: https://developer.apple.com/documentation/swiftui/spring
[sw-spring]: https://developer.apple.com/documentation/swiftui/animation/spring(duration:bounce:blendduration:)
[sw-spring-legacy]: https://developer.apple.com/documentation/swiftui/animation/spring(response:dampingfraction:blendduration:)
[sw-interactive]: https://developer.apple.com/documentation/swiftui/animation/interactivespring(response:dampingfraction:blendduration:)
[apple-numeric]: https://developer.apple.com/tutorials/data/documentation/swiftui/contenttransition/numerictext(countsdown:).json
[wwdc23]: https://developer.apple.com/videos/play/wwdc2023/10158/
[wwdc18]: https://developer.apple.com/videos/play/wwdc2018/803/
[carbon]: https://carbondesignsystem.com/elements/motion/overview/
[carbon-chor]: https://carbondesignsystem.com/elements/motion/choreography/
[atl]: https://atlassian.design/foundations/motion
[atl-apply]: https://atlassian.design/foundations/motion/applying-motion
[slds-move]: https://v1.lightningdesignsystem.com/kinetics/choreography/making-things-move/
[slds-impl]: https://v1.lightningdesignsystem.com/kinetics/implementing-kinetics/
[slds-over]: https://v1.lightningdesignsystem.com/kinetics/overview/
[slds-tokens]: https://v1.lightningdesignsystem.com/design-tokens/
[spectrum]: https://spectrum.adobe.com/page/motion/
[mdc]: https://raw.githubusercontent.com/material-components/material-components-android/master/docs/theming/Motion.md
[ax-std]: https://raw.githubusercontent.com/androidx/androidx/androidx-main/compose/material3/material3/src/commonMain/kotlin/androidx/compose/material3/tokens/StandardMotionTokens.kt
[ax-exp]: https://raw.githubusercontent.com/androidx/androidx/androidx-main/compose/material3/material3/src/commonMain/kotlin/androidx/compose/material3/tokens/ExpressiveMotionTokens.kt
[fl-dur]: https://raw.githubusercontent.com/microsoft/fluentui/master/packages/tokens/src/global/durations.ts
[fl-curve]: https://raw.githubusercontent.com/microsoft/fluentui/master/packages/tokens/src/global/curves.ts
[fl-pr]: https://zzxbaibai.2077825672.workers.dev/microsoft/fluentui/pull/33353
[fl-diff]: https://socket.dev/npm/package/@fluentui/react-motion/diff/9.6.7
[polaris]: https://raw.githubusercontent.com/Shopify/polaris/main/polaris-tokens/src/themes/base/motion.ts
[atl-dur]: https://unpkg.com/@atlaskit/motion/dist/esm/utils/durations.js
[atl-curve]: https://unpkg.com/@atlaskit/motion/dist/esm/utils/curves.js
[sp-tokens]: https://unpkg.com/@spectrum-css/tokens/dist/css/global-vars.css
[sp-vars]: https://unpkg.com/@spectrum-css/vars/dist/spectrum-global.css
[tversky]: https://hci.stanford.edu/courses/cs448b/papers/Tversky_AnimationFacilitate_IJHCS02.pdf
[heer]: https://idl.cs.washington.edu/files/2007-AnimatedTransitions-InfoVis.pdf
[robertson]: https://faculty.cc.gatech.edu/~stasko/papers/infovis08-anim.pdf
[dragicevic]: https://cs.au.dk/~elm/pdf/timedistort.pdf
[chevalier]: https://hal.archives-ouvertes.fr/hal-01054408v1
[bartram]: https://www.interruptions.net/literature/Bartram-IJHCS03.pdf
[liu]: https://web.cs.wpi.edu/~claypool/papers/frame-variation-chi-23/paper.pdf
[nvidia]: https://research.nvidia.com/publication/2024-08_variable-frame-timing-affects-perception-smoothness-first-person-gaming
[nureg]: https://www.nrc.gov/docs/ML2016/ML20162A214.pdf
[wcag231]: https://www.w3.org/WAI/WCAG22/Understanding/three-flashes-or-below-threshold.html
[g176]: https://www.w3.org/WAI/WCAG22/Techniques/general/G176
[wcag222]: https://www.w3.org/WAI/WCAG22/Understanding/pause-stop-hide.html
[wcag233]: https://www.w3.org/WAI/WCAG22/Understanding/animation-from-interactions.html
[exida]: https://www.exida.com/Blog/why-should-i-use-an-alarm-deadband
[hexagon]: https://aliresources.hexagon.com/mining/shut-up-fixing-chattering-and-fleeting-alarms
[emerson]: https://www.emerson.com/documents/automation/alarm-management-en-57058.pdf
[controlcom]: https://control.com/technical-articles/going-gray/
[tatsoft]: https://docs.tatsoft.com/display/FX/ISA-101+HMI+Compliance+How-to
[discourse]: https://meta.discourse.org/t/display-same-rank-when-score-is-the-same/267579/5?tl=en
[hello]: https://www.hellointerview.com/community/questions/realtime-game-leaderboard/cm4t0qbr9004988ilmum8jm06
[bostock-const]: https://bost.ocks.org/mike/constancy/
[bostock-path]: https://bost.ocks.org/mike/path/
[flip]: https://aerotwist.com/blog/flip-your-animations/
[juckett]: https://www.ryanjuckett.com/damped-springs/
[nng-duration]: https://www.nngroup.com/articles/animation-duration/
[nng-role]: https://www.nngroup.com/articles/animation-purpose-ux/
[nng-response]: https://www.nngroup.com/articles/response-times-3-important-limits/
[rail]: https://web.dev/articles/rail
[webdev-anim]: https://web.dev/articles/animations-guide
[webdev-prm]: https://web.dev/articles/prefers-reduced-motion
[gmt]: https://gomakethings.com/preventing-layout-shift-with-numbers-using-css/
[devto]: https://dev.to/cruip_com/how-to-make-an-animated-number-counter-with-tailwind-css-fif
[mdn-fvn]: https://developer.mozilla.org/en-US/docs/Web/CSS/font-variant-numeric
[mdn-vt]: https://developer.mozilla.org/en-US/docs/Web/API/View_Transition_API
[numberflow]: https://number-flow.barvian.me/
[odometer]: https://github.hubspot.com/odometer/
[aggrid]: https://www.ag-grid.com/javascript-data-grid/flashing-cells/
[smoothie]: https://raw.githubusercontent.com/joewalnes/smoothie/master/smoothie.js
[uplot]: https://github.com/leeoniya/uPlot
[uplot-demo]: https://raw.githubusercontent.com/leeoniya/uPlot/master/demos/stream-data.html
[grafana-ui]: https://raw.githubusercontent.com/grafana/grafana/main/packages/grafana-ui/package.json
[motion-layout]: https://motion.dev/docs/react-layout-animations
[motion-trans]: https://motion.dev/docs/react-transitions
[motion-dom]: https://cdn.jsdelivr.net/npm/motion-dom/dist/es/animation/generators/spring.mjs
[fm-defaults]: https://cdn.jsdelivr.net/npm/framer-motion/dist/es/animation/utils/default-transitions.mjs
[vue-tg]: https://vuejs.org/guide/built-ins/transition-group
[rs-const]: https://raw.githubusercontent.com/pmndrs/react-spring/main/packages/core/src/constants.ts
[rs-config]: https://raw.githubusercontent.com/pmndrs/react-spring/main/packages/core/src/AnimationConfig.ts
[rs-value]: https://raw.githubusercontent.com/pmndrs/react-spring/main/packages/core/src/SpringValue.ts
[android-dyn]: https://developer.android.com/reference/androidx/dynamicanimation/animation/DynamicAnimation
[android-springforce]: https://developer.android.com/reference/androidx/dynamicanimation/animation/SpringForce
[android-customize]: https://developer.android.com/develop/ui/compose/animation/customize
[ax-springforce-src]: https://android.googlesource.com/platform/frameworks/support/+/refs/heads/androidx-main/dynamicanimation/dynamicanimation/src/main/java/androidx/dynamicanimation/animation/SpringForce.java
[ax-springanim-src]: https://android.googlesource.com/platform/frameworks/support/+/refs/heads/androidx-main/dynamicanimation/dynamicanimation/src/main/java/androidx/dynamicanimation/animation/SpringAnimation.java

