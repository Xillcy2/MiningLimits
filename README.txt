Mining Limits 2.3.2 for Meitou (the open-source Kenshi engine). Code mod, API version 11. Needs the newest Meitou: built and tested on
Meitou 0.53.0.

Ore rocks run dry and refill over game days, so mining pushes you to new fields instead of one rock paying for everything.

WHAT IT DOES
- Each rock holds 100 ore at 100% richness: a rock with Iron Quality 80 holds 80, a 150% one 150 (a quarter to three times).
- An empty rock refills over 10 game days, starting half a day after the last ore was taken (so even one miner can empty it).
- A mined-out rock stays closed until it has refilled a quarter, so miners don't walk back for every single ore.
- Its miners move to the nearest rock of the same ore within 150 m (a setting) that has ore and a free place: jobs are pointed at the new rock, an
  ordered miner is ordered there. If there is none they stop.
- "Only rocks inside your outposts" (off by default): miners only move to rocks inside one of your outposts. With walls going round the outpost,
  inside means inside the walls; without, within the outpost's area (20 m past its farthest building, at least 125 m).
- "Keep away from enemies" (50 m by default, 0 = off): miners don't walk to a rock with an enemy standing that close to it (anyone whose faction
  attacks yours on sight and who is up and free: not knocked out, caged or carried).
- Miners who had to stop keep their job on the dry rock and go back to work by themselves as soon as a rock they may take has ore, a free place
  and no enemy near (checked every second), not only when their own rock refills.
- With auto-haul on and a storage nearby, the ore left in the dry rock is carried along to the storage.
- An order to mine a mined-out rock is refused with when it has ore again and where the nearest rock with ore is (and whether it is outside your
  outposts).
- The rock's panel shows "Ore left: 64/80" under its quality (hover it for the refill), and the status "Mined out".
- Hold Alt: rocks near the camera show how much ore they have left, like the game's labels on items on the ground; with "Only rocks inside your
  outposts" on, rocks outside them read "(outside)".
- "Ore bar over miners" (on by default): each of your miners at a rock shows the game's floating task bar with what the rock has left ("Iron rock:
  63 of 100 ore left"), filled by the share left.
- Messages: who moved where; why miners stopped (no free place, enemies near, nothing inside your outposts, the field is dry) with the nearest rock
  with ore; when stopped miners went back to work; and when a rock you had to leave has ore again.
- Built mines (off by default): only yours (towns' mines never run dry), and a dismantled and rebuilt mine keeps the spot's ore.
- Saved with your game. A save whose Mining Limits data is in an older format (the first release's) loads with every rock full.

SETTINGS (Esc > Settings > Mod settings > Mining Limits; they apply at once)
Ore per rock, Refill time, Reopens at, Refills while being mined, Richer rocks hold more; When a rock runs dry: Miners move to the next rock, Look
for the next rock within (m), Only rocks inside your outposts, Keep away from enemies (m); Messages and labels: Messages, Ore labels with Alt, Ore
bar over miners; What runs out: Natural rocks, Built mines, and which ores run out (iron, copper, carbon; stone is off).

CHECKING IT
F10 > "Mining limits: rock at screen centre" (with Only rocks inside your outposts on it also says whether the rock is inside an outpost, and inside its
walls). The log (versions\<version>\log.txt) says "MiningLimits: ready: ..." with the settings and the parts that are on.

INSTALL
Copy this MiningLimits folder into Kenshi\mods (replace the folder of an older version: it had more files), and add MiningLimits.mod to the end of
your mod list (or tick it in the launcher). The folder holds MiningLimits.dll, meitou.json, MiningLimits.mod and this README.

HISTORY
- 2.3.2: for the newest Meitou (built and tested on 0.53.0). The mod works again: 0.53.0 changed how a mine produces ore, so the
  whole mod had switched itself off.
- 2.3.1: for the newest Meitou (built and tested on 0.28.2). Job miners skip mined-out rocks again: the game's check of whether
  a job can run now says why a job is stuck, and the mod had stopped hooking it. The Alt labels hide behind buildings again.
- 2.3.0: one build for the newest Meitou (needs 0.23.1 or newer). Works on Meitou 0.23.1: 0.23 changed the game's check of whether a job can run,
  so job miners went on working mined-out rocks, and how label text is measured, so holding Alt near rocks stopped the mod. Both fixed.
  MiningLimits.settings.json is no longer read (the Mod settings page holds the settings).
- 2.2.1: works on Meitou 0.23 (the job check and the label text size, as above), keeping the builds for older games.
- 2.2: "Ore bar over miners" (Meitou 0.22 and later). Works on Meitou 0.22: 0.22 dropped the setting the mod read for how far auto-haul carries
  ore, which stopped the messages, the move to the next rock and the leftover ore being carried off; it now uses the game's own storage range (the
  original's, about 650 m).
- 2.1: "Only rocks inside your outposts", "Keep away from enemies", and stopped miners going back to work by themselves.
