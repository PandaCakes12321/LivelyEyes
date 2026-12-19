# LivelyEyes

A Dalamud plugin for FINAL FANTASY XIV that makes your character's eyes move like a real person's.

- Small natural eye movements and the odd glance around, instead of a fixed stare.
- Eyes follow people who walk past you for a few seconds, then look elsewhere. Moving people catch your eye first; minions can too.
- The head and neck turn a little when someone is further to the side, smoothly.
- With someone targeted, you look at them, now and then glancing at another part of them.
- Someone who targets you gets a look back, only in the first seconds after they target you.
- The face comes alive a little too: a hint of a smile, brows lifting, lids relaxing, lips pressing. Every moment is made of your own face's expressions (measured from the game's animations for every race and face), left and right always matching, and it stays out of the way while the game makes a face itself. One "alive" slider, plus one per area (eyelids, brows, mouth, cheeks, jaw, nose).
- Three styles (Subtle, Natural, Lively), four slots for your own setups, everything else under Advanced.
- Off in Group Pose, duties and combat unless you turn it on there.

Only your own screen is changed. Optionally, with the Slappy & Grabby fork's testing build, your pairs see your eyes and head move too; Slappy is not needed for anything else.

## Commands

- `/livelyeyes` opens the settings.
- `/livelyeyes on`, `/livelyeyes off`, `/livelyeyes toggle`.

## Install

Add `https://raw.githubusercontent.com/PandaCakes12321/Targetlines/repo/pluginmaster.json` under Dalamud Settings → Experimental → Custom Plugin Repositories, then install LivelyEyes from the plugin installer.

## Build

```
dotnet build LivelyEyes/LivelyEyes.csproj -c Release
```

The packaged plugin is written to `LivelyEyes/bin/Release/LivelyEyes/latest.zip`.
