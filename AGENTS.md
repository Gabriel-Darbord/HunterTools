# HunterTools

Read README.md first. Test cheats for the user's own hunter, used while
testing BeTheMonster and MonsterSpawner. Started 2026-12-05 (Claude), when
the user asked to move godmode, flight and teleport out of BeTheMonster.

- Independent repository: no code, launcher or configuration may depend on a
  sibling mod or on the personal profile tool (ModProfiles). Build outputs
  and the manifest are consumed externally.
- Profiles: develop, build and stage here only. Installing, switching
  profiles and editing ModProfiles' registry need the user's explicit OK for
  that action.
- Never write the game executable, its archives or files in the game folder
  while the game runs. Do not invent offsets: every native address here is
  checked against its instruction bytes before use, and a mismatch disables
  that feature instead of guessing.
- Local only. Do not add network packets or anything that tries to make the
  cheats visible to other players.
- `reference\` clones are for reading. Do not copy their code without keeping
  their license and attribution.
- Build: `Build.cmd` (scripts\Build.ps1). Commit work in this repository
  (no remote; never push). Commits end with the Co-Authored-By line the
  session gives.
