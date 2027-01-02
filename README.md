# 2B11 Sani (SPT 5.0)

Adds the **2B11 "Sani" 120 mm mortar** to Escape from Tarkov: carry it into a raid, set it up, get on it and shell a spot you pick on a view of the map from above.

- The mortar is a 5x4 item that weighs 15 kg, and its rounds are 1x3 items of 5 kg. Prapor sells both (LL3), and they are on the flea market.
- You carry it in your backpack, on your sling or on your back, and take it in your hands like a weapon. While you have it with you, weight slows your sprint as much as your walk, down to 70% of full speed at most.
- You set it up much like a tripwire: a preview shows where it will stand, then your character puts the baseplate down, spreads the legs and pushes the barrel over onto them.
- Once it stands, it blocks the way like any other solid object, and anyone can use it or pick it up again. While you are on it, you turn it and raise or lower the barrel by hand.
- Aiming shows the map from above with a cursor, the blast radius, and where the barrel points right now.
- When you fire, your character walks up to the muzzle and puts the round in with both hands. Rounds drop down the barrel, fly along a curve from the muzzle to where you aimed, whistle on the way down and explode with the game's own artillery blast.
- Crates with four rounds lie at military checkpoints and bases on nine maps. Put one down near the mortar and it opens: whoever is on the mortar then loads straight from it.
- Mark a target with a Vortex Ranger, and everyone at a mortar sees the azimuth, range and mils to hit it.
- Works with Fika, including a headless host.

The explosion's look, radius and damage are placeholders for now.

## Install

Copy the contents of `Sani.zip` (or `dist\`) into the SPT folder:

```
SPT_Runtime\user\mods\Sani\               server mod, bundles (config.json is created on first start)
BepInEx\plugins\Sani\Sani.Client.dll
BepInEx\plugins\Sani\Sani.Fika.dll        only needed with Fika
```

This version is for SPT 5.0 (EFT 1.3.5).

Without Fika, delete `Sani.Fika.dll`. The mod also works with it left in place, but BepInEx then logs an error about the missing Fika every time the game starts.

With Fika, everyone in the raid needs the same version of both plugins: the host, the headless client and every player. The host decides who is on a mortar and deals all the damage.

## Using it

1. Take the mortar in your hands with the key of the weapon slot it is in, or choose **Deploy** in its menu in your inventory, wherever you carry it. Either way you go straight on to picking a spot. You can walk around with it, but lying down puts it away.
2. A preview follows where you look. It is green where the mortar can stand: level ground, some room in front of you, and open sky above it.
3. Hold **Fire** (left mouse) to set it up there, which takes 4 seconds by default. Letting go, moving off or pressing something else stops the set-up. Draw a weapon to put the mortar away again. **Escape** hides the preview, and **Fire** brings it back.
4. Look at the mortar and choose **Use** to get on it, or **Pick up** to pack it up and take it back, which also takes 4 seconds by default and stops when you move or press something. You can do that from any side: you stay where you are if the barrel is within reach, and step closer if it is not. It stays in your hands, ready to set up again, and has its place on your back or sling if there is room, otherwise in your backpack. Nobody can use or pick up a mortar that someone else is on. A mortar that is still standing when you leave the raid stays behind.
5. On the mortar:

| Control | What it does |
|---|---|
| A / D | Turn the mortar |
| W / S | Raise / lower the barrel: higher lands closer, lower lands farther |
| Mouse | Turn the mortar and raise / lower the barrel in small steps. The game's key for looking around still turns your head |
| Right mouse | View from above, for as long as you hold it. Turn off **Aiming > Hold to aim** to press it once to open the view and again to close it |
| Mouse, in that view | Move the cursor; the barrel follows it |
| Mouse wheel, in that view | Zoom. Change the keys with **Aiming > Zoom in** and **Zoom out** |
| Left mouse | Load and fire a round, from a crate nearby or from your gear |
| F | Get off |

The panel shows where the barrel points: `AZ` is the azimuth in degrees, `MIL` the angle of the barrel in NATO mils (6400 to a full circle, so 45° is 800), and `RANGE` how far a round flies.

In the view from above, the ring is the blast radius. It is green when a round would land there, yellow while the barrel is still turning or you are reloading, and red when something is in the way of the barrel and the server has `Mortar.SafetyChecks` on. With that off, as it is by default, the round goes off against whatever is in the way: the ring shows where. The small dot is where the barrel points right now, and your rounds in the air show the seconds until they land, or just a cross there (see **Impact marker** below). This view leaves out fog and any goggles or visor you are wearing. It is as light or dark as the raid itself, so at night you see little of the ground unless the server has `Mortar.LightUpView` on.

Walls, fences and other solid cover protect whoever is behind them from the blast, as with the game's grenades.

While your character is loading, the mortar keeps still and you cannot get off. If they die before letting go of the round, it is not fired.

Keys follow your own bindings in the game, except the zoom, which has its own.

### Marking targets

1. Look through a Vortex Ranger 1500 (right mouse) and press **Fire** (left mouse). The mark goes exactly where the display measures. Marking again moves your mark; each player has one.
2. Everyone who is on a mortar, within 10 m of one or carrying one sees it, for 60 seconds. It looks and sounds like a Fika ping, and shows the azimuth, range and mils from that mortar, or from where you stand while you still carry it. Nobody else sees it, not even whoever marked it: they only get a message with the distance.
3. On the mortar, match `AZ` and `MIL` on the panel to the numbers on the mark, and fire.

The marks show on the view from above too, and disappear while you aim a weapon. Without Fika it works the same, for your own marks.

### Ammo crates

A crate is a 4x3 item that holds four rounds. It weighs 1 kg empty and about 5 kg full, because rounds are 83% lighter while they are in it (`Items.CrateWeightReduction`). Look for it next to ammo boxes at checkpoints, camps and bases on Customs, Woods, Shoreline, Interchange, Reserve, Lighthouse, Streets of Tarkov, Ground Zero and Terminal. By default each of those places has one in 25% of raids.

The flea market also has crates, always full. You can sell yours there too, but only empty: the game does not let you list a container with something in it.

1. Look at a crate and choose **Pick up**. You need room for it in your backpack. It stays in your hands, and you go straight on to picking a spot for it. **Search** opens it where it lies, as with any container. A crate that lies on its side is taken into your backpack without that.
2. Put it down the same way as the mortar: hold **Fire** where the preview is green. It needs fairly level ground, at least 2 m between it and the mortar, but no open sky. **Deploy** in its menu takes a crate from your backpack back into your hands.
3. Within 5 m of a mortar it opens, and you can see the rounds that are left. Every crate that lies upright does this, so one that was there already works too. When the mortar is packed up, it closes again.
4. On the mortar, rounds come from the nearest open crate first, and from your gear once the crates are empty. The panel counts both. You can refill a crate with loose rounds.

The places are listed in `crates.json` next to the server config. An update replaces that file.

## Server config (`SPT_Runtime\user\mods\Sani\config.json`)

The server creates this file with the defaults below the first time it starts, so updating the mod keeps your settings. Settings that are new in an update are added to it. Values out of range are clamped. Everyone in the raid uses the server's values. Restart the server and the game after changing it.

| Setting | Default | What it does |
|---|---|---|
| `Mortar.MinRange` | 40 | Closest point it can hit, in metres |
| `Mortar.MaxRange` | 800 | Farthest point it can hit, in metres |
| `Mortar.ReloadSeconds` | 4 | Seconds between two shots |
| `Mortar.LoadSeconds` | 1.5 | Seconds your character takes to put the round in the barrel after you press fire. The time between two shots includes it. 0 skips it |
| `Mortar.DispersionPercent` | 1 | How far rounds land off target, in percent of the range |
| `Mortar.TraverseSpeed` | 25 | Speed of A / D, in degrees per second |
| `Mortar.ElevationSpeed` | 8 | Speed of W / S, in degrees per second |
| `Mortar.FlightSpeed` | 1.5 | 1 is roughly realistic, 2 halves the time in the air |
| `Mortar.SetUpSeconds` | 4 | Seconds it takes to set the mortar up |
| `Mortar.PickUpSeconds` | 4 | Seconds it takes to pick the mortar up |
| `Mortar.CrateSetUpSeconds` | 1.6 | Seconds it takes to put a crate down |
| `Mortar.CratePickUpSeconds` | 1.6 | Seconds it takes to pick a crate up |
| `Mortar.CrateRange` | 5 | How far from the mortar a crate can stand to supply it, in metres |
| `Mortar.MarkSeconds` | 60 | How long a marked target stays visible, in seconds |
| `Mortar.MarkViewRange` | 10 | How close to a mortar you have to be to see marked targets, in metres |
| `Mortar.UnlimitedRounds` | false | Fire without using up rounds |
| `Mortar.SafetyChecks` | false | Refuse to fire when something is in the way of the barrel. Does not change where the mortar can be set up |
| `Mortar.AllowAiming` | true | Right mouse shows the view from above. Off: players only have the panel and marked targets to aim by |
| `Mortar.LightUpView` | false | Adds some light to the view from above, so that players can see the ground at night |
| `Explosion.FullDamageRadius` | 3.5 | Full damage within this distance, in metres |
| `Explosion.Radius` | 18 | Damage fades to nothing at this distance, in metres |
| `Explosion.Damage` | 110 | Damage to every body part within the full damage radius |
| `Explosion.Fragments` | 45 | Number of fragments |
| `Explosion.FragmentId` | `66ec2aa6daf127599c0c31f1` | Ammo the fragments behave like (the game's own 82 mm shells) |
| `Explosion.ContusionRadius` | 28 | How far away the blast still stuns, in metres |
| `Items.TraderId` | `54cb50c76803fa8b248b4571` | Trader that sells both items (Prapor); empty to not sell them |
| `Items.TraderLoyaltyLevel` | 3 | Loyalty level needed |
| `Items.MortarPriceRoubles` | 420000 | |
| `Items.RoundPriceRoubles` | 38000 | |
| `Items.MortarWeight` | 15 | Kilograms |
| `Items.RoundWeight` | 6 | Kilograms, outside a crate |
| `Items.CrateWeight` | 1 | Kilograms, without rounds |
| `Items.CrateWeightReduction` | 83 | How much lighter rounds are while they are in a crate, in percent. 0: no difference, 100: they weigh nothing |
| `Items.CrateOnFleaMarket` | true | Full crates can be bought on the flea market, and empty ones sold |
| `Items.CratePriceRoubles` | 15000 | What an empty crate is worth to traders and on the flea market. The rounds in a full one are added to that |
| `Items.CrateSpawnChance` | 25 | Chance in percent that there is a crate, for each place in `crates.json`; 0 for none |

## Client settings (F12)

- **Aiming > Sensitivity**: speed of the cursor on the view from above.
- **Aiming > Mouse speed on the mortar**: how fast the mouse turns the mortar and raises the barrel, on top of your own mouse sensitivity. 0 turns it off: the mouse only looks around then.
- **Aiming > Invert pitch**: moving the mouse up lowers the barrel, or moves the cursor down on the view from above, and the other way round. Off by default. The game's own invert setting does not change either.
- **Aiming > Hold to aim**: keeps the view from above open while you hold the aim key. On by default. Off: one press opens it and the next closes it. The game's own aim setting does not matter.
- **Aiming > Zoom in** and **Zoom out**: the keys that zoom that view. The mouse wheel by default (`WheelUp` and `WheelDown`), whatever it does in the game itself. Any other key zooms for as long as you hold it. **Reset** brings the wheel back.
- **Aiming > Turn with mortar**: that view turns along with the mortar. On by default. Off: its top stays where the mortar pointed when you opened it.
- **Aiming > North up**: keeps north at the top of that view, whatever the setting above says. Off by default.
- **Placing > Hold to set up**: hold fire while your character sets something up; letting go stops it. On by default. Off: press fire once.
- **Firing > Queue shots**: if you are holding fire when the reload is over, the next round goes off. Letting go before that fires nothing. On by default. Off: every round takes a new press.
- **Interface > Control hints**: shows the keys you can use while you carry or set something up, or man a mortar, and the line about the spot under the preview. On by default. With it off, the preview still turns red where something cannot stand, and pressing **Fire** there tells you why.
- **Interface > Set-up and pick-up timer**: the message with the seconds left while you set something up or pick it up. Off by default.
- **Interface > Impact marker**: what the view from above shows where your rounds in the air will land. `Timer`, the default, shows the seconds left, `Icon` a simple cross, `Off` nothing.
- **Mortar ping > Show**: shows marked targets. On by default. Off: you can still mark targets for others.
- **Mortar ping > Scale**: size of the marker and its text.
- **Mortar ping > Color**: color of every marker you see, and its text. White, the default, leaves each marker the Fika ping color of whoever made it.
- **Mortar ping > Font**: Bender in five styles, or Arial in two.
- **Sound > Volume**: volume of the mortar.

## Item IDs

| Item | ID |
|---|---|
| 2B11 "Sani" 120mm mortar | `6770d2b11a5a4e1f3c7b0a01` |
| 120mm OF-843B mortar round | `6770d2b11a5a4e1f3c7b0a02` |
| Crate of 120mm OF-843B mortar rounds | `6770d2b11a5a4e1f3c7b0a03` |

## Building

Requirements: .NET SDK 10, and Python 3 with `UnityPy`, `etcpak`, `numpy` and `Pillow` for the bundles. The client compiles against the SPT 5 install (`BepInEx\interop`, `BepInEx\core`, `BepInEx\plugins\sptushonka`, and `BepInEx\plugins\Fika` for the Fika add-on).

```powershell
dotnet build Sani.proj                      # bundles (if changed) + server + client + Fika add-on -> dist\ and Sani.zip
dotnet build Sani.proj -p:Deploy=true       # also copies into the SPT install
dotnet build Sani.proj -p:SPTPath="D:\SPT"  # use another SPT install
dotnet build Sani.proj -t:PortModel         # redo assets\ from the source .fbx (Blender 5)
python -P tools\make_sounds.py assets\sounds  # redo assets\sounds\
```

| Folder | Contents |
|---|---|
| `Server\` | Items, trader offers, crate places and config |
| `Client\` | Carrying, placing, using, aiming, marking targets, rounds and explosions |
| `Fika\` | Keeps all of that in step between players |
| `assets\` | The four models split from the source `.fbx` (mortar, round, closed crate, open crate) and the sounds |
| `bundles\` | The mortar, the round and the crate, ready for the game |
| `tools\` | Scripts that make `assets\` and `bundles\` |
