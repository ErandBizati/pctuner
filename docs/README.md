# PcTuner documentation

Start with the [project README](../README.md). These pages hold the detail: what was built, how it was
checked, and what was not.

| Page | What is in it |
|---|---|
| [status.md](status.md) | What is built, and how far each part has been proven on a real PC |
| [views.md](views.md) | Every page of the dashboard; how the processor, memory and graphics card are drawn; Customize |
| [how-it-works.md](how-it-works.md) | The projects, how findings are decided, long-term checks, reading the numbers, robustness |
| [spikes.md](spikes.md) | What counts as a spike, how it is tied to a program, what it cannot say |
| [why-panels.md](why-panels.md) | What is using the processor, the graphics card and memory, why, and what you can do; how to add an explanation |
| [storage.md](storage.md) | Drive map, live writes, leftovers, and the rules for removing anything |
| [device-watch.md](device-watch.md) | The sound and device watch: it flags signs that a sound device has dropped or stopped taking audio. What it watches, what it cannot tell, and that it has not yet caught a real failure on the development PC |
| [guided-fixes.md](guided-fixes.md) | Step-by-step fixes you perform yourself; PcTuner only opens the right Windows page and checks again afterwards. Includes how to add one |
| [what-is-kept.md](what-is-kept.md) | Every file PcTuner writes, what is in it and for how long |
| [overhead.md](overhead.md) | What PcTuner itself costs, measured |
| [motion.md](motion.md) | When the dashboard animates and the motion styles |
| [security.md](security.md) | What PcTuner defends and what it does not |
| [building.md](building.md) | Building, running, the demo, the tests and the standalone build |

![A guided fix for sound, followed step by step (demo data)](guided-fix.png)

## Design and research

| Where | What |
|---|---|
| [design/motion.md](design/motion.md) | The motion design reference: principles, published values and sources |
| [design/motion-primer.html](design/motion-primer.html) | The same ideas as demos you can play; open it in a browser |
| [design/storage-spikes-leftovers.md](design/storage-spikes-leftovers.md) | The design note for spikes, the drive map, live writes and leftovers |
| [design/device-watch.md](design/device-watch.md) | The design note for the sound and device watch and the guided fixes: what was measured first, and what a review changed |
| [motion/](motion) | Contact sheets of the main transitions |
| [`reports/`](../reports), [`research_notes/`](../research_notes) | The research behind the feature list, with the notes it was written from |
