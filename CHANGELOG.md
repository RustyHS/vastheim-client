# Changelog

## 0.6.6
- Security fix: the names of event videos and sounds that a server sends are now checked before they are saved. Before this, a
  malicious server could have written a file outside the cache folder. Please update, even if you only play on Vastheim.

## 0.6.4
Everything for the next test. 0.6.3 was never released on its own, it is in here too (see below).
New things only do something on a server that switches them on.
- **Event show**: the server can put a big screen into the world. Videos play on it for everyone at the same time.
  If you are far away or can´t see the screen, the video shows small in the top right corner.
- **Announcer**: event announcements play in full quality with the same speaker echo as live announcements, and the text
  shows big on screen. The files load in the background when you join (`BepInEx\cache\vastheim_media`), so they start instantly.
- **Kill feed and callouts**: kills and deaths show in the top right. First blood, kill streaks, double kills and more get a
  big callout with the announcer voice. Your own kills are highlighted.
- **Bounty**: whoever is on a 5 kill streak gets a golden light and a crown over their head. Take them down for extra points.
- **Points and Hall of Heroes**: wins, kills and streaks give points during the event. At the end the best Vikings and clans
  are shown on screen.
- **Show effects**: fireworks, golden light pillars that show you where the next game starts (with a marker at the edge of
  your screen), event music and lightning.
- **Your seat at the stage**: when the show seats you, you stay seated while the host talks and the videos play (you can still
  look around). You are free again as soon as a game starts.
- **The iron run**: convoys and ambushes. One team pulls carts full of iron from their camp to their own base, the other
  team hunts them on the road. The convoy gets a marker on its base, the raiders get a marker on the convoy that moves
  with the carts. Pull a cart into your base or carry iron in (a cart counts double). The score and time are at the top.
- **The raid by ship**: attackers start right in the boats, and when the fleet sails every attacker gets Moder´s
  tailwind. The first one ashore makes a beachhead.
- **Event gear**: your gear for each game goes straight into your inventory and replaces the gear from the game before,
  so your bag doesn´t fill up. You eat the food from the kit automatically, start rested and with full health, and your
  skills are set to at least 50 for the event.
- **The finale**: a boss fight together with everyone. When it starts you get a bow and fire arrows, every arrow that flies
  at the boss counts, and a boss bar shows how far you got. Players can´t hurt each other while it lasts.
- **Jarl duels**: when two players duel in the middle of the theater, only those two can hit each other.
- **Clan menu** at your ward (Shift + E): found or join a clan, invite players, declare raids, see planned raids and
  make offerings to Odin for protection. The war banner and the outpost stone are in the hammer when the server has clans on.
- Clan tags next to player names, and your plots on the map.
- Graves: your gear stays in your grave and only you can take it out. Other players can only take materials.
- Loading screens that hang now give you a way out sooner.
- Camera mode (admins): new director panel with groups, search, a map and an automatic director.

## 0.6.3
New things for the rules of the next tests. They only do something on a server that switches them on.
- **Clans and declared raids**: `!clan` and `!raid` in the chat (or `/clan` and `/raid` in the console). `!clan help` and
  `!raid help` show what you can do.
- **Team dots**: during a raid a small dot over other players shows your side (green), the other side (red) and players who
  are not part of it (grey).
- **Zones on the map**: the server can draw the borders of its zones on the map and the minimap. Near a border, glowing
  posts show where it runs, and when you cross it you see the name of the zone and its rules.
- Looking at a ward shows its plot: zone, clan and shield.
- The server can let you keep your gear when you die, only materials go into the grave. In a raid, the players taking part
  can keep everything.
- Once after you spawn the mod tells the server what your character brings (items, skills), for events with fresh characters.

Fixes from the first player test:
- Voice chat was choppy and quiet. It buffers a bit more now, short gaps no longer cut words off, and quiet microphones
  get louder. Announcements from the admins have less echo and are easier to understand.
- Player markers on the map jumped between players. Fixed, and the map costs less FPS in big crowds.
- The FPS line in the top left disappeared after your first death. On Vastheim servers it stays now.
- Guardian powers at the start stones could not be taken inside the spawn protection zone.
- Join Vastheim: suggests the character you last played on Vastheim. With Steam Cloud saves a new character was sometimes
  not remembered and you had to make a new one.
- The Vastheim loading screen could stay on screen for minutes. After 15 s it shows a hint and ESC closes it, and it goes
  away when you end up back in the main menu.
- Camera mode (admins): switching to the next player kept jumping between the same 2-3 players.
- If a loading screen hangs after a teleport or respawn, the log now says what the game is waiting for. That helps with bug reports.

## 0.6.2
- **Join Vastheim** in the main menu: the Vastheim logo and one big button that takes you straight to the Vastheim server.
  Under the button you see if the realm is open and how many Vikings are online, or when it opens next.
- After the button you get a Vastheim character screen (a fresh Viking is best, races and classes are coming later) and a
  loading screen with tips and its own music, then the Valkyrie flies you in.
- The button reads the realm status from vastheim.com every 20 seconds while you are in the main menu.
  `StatusUrl` empty in the config turns that off. `MenuLogo = 0` brings back the Valheim logo, `JoinButton = false` hides the button.
- Fixed: with the mod, players never collided with each other, on every server. Now collision is normal again.
  On a Vastheim server it is only off where it gets really crowded: around the start stones, right after you spawn and when
  several players stand right on top of you. Admins can switch it while the server runs.
- Fixed: `!bug` and `!status` did nothing when you were the only player on the server (Valheim only sends chat to other players).
  They now go straight to the server.

## 0.6.1
- Fixed: in a crowd your memory grew by up to 2 GB per hour. Players far away are drawn with pre-baked animations, and
  hair, beards and capes are a separate copy for every player, so every new player near you baked all animations again
  and never freed them. Now identical parts share one set. In a 1,000 player fight memory now stays flat, and the FPS
  went up by 10-19 %.
- Fixed: weapon swing trails and big ore rocks left some memory behind every time they disappeared (Valheim only cleans
  that up once per hour, with a stutter).
- Graves of other players that just lie there cost much less now: no physics, no shadows beyond 25 m, no particles beyond
  15 m. With 2,500 graves around you: 27 instead of 20 FPS.
- F8 (turns the crowd optimizations off for yourself) now only works for admins on Vastheim servers. With 1,000 players
  around you it tanks your FPS.
- Fixed: in a dense crowd your FPS and memory slowly got worse over time. Players near you kept switching between full and
  simplified detail several times per second, and every switch left some memory behind. In a 60 minute test in a crowd of
  1,000 players the FPS went from 48 to 43 and memory grew by about 19 MB per minute. Now players only switch when they
  really come closer or move away. In the same crowd the FPS stayed at about 50 over 20 minutes, with almost no memory growth.
- Fixed: every voice stream that ended left a bit of memory behind.
- Event: the server can turn on PvP for everyone. Then the PvP switch in your inventory is locked.
- Event: voice announcements from the admins start and end with a short sound.

## 0.6.0
The event features only do something if the server switches them on. On other servers nothing changes.
- **Proximity voice chat**: hold `B` to talk, you hear people from where they stand. In a crowd you hear the 8 closest voices.
  `/vgroup join <name>` puts you in a voice group that hears each other anywhere, `/vmute <name>` mutes someone for you,
  `/voice test` plays your own microphone back to you.
- **Spawn protection**: a few seconds without damage after every respawn (ends when you attack), and a zone around the
  start stones where players can't hurt each other and nobody can build.
- **Sleeping**: shows how many Vikings are in bed when someone tries to sleep. The server decides how many are needed.
- **Announcements**: text, countdowns and voice announcements from the admins show up for everyone.
- The zone around the start stones works both ways: nobody gets hit inside it, and nobody can hit out of it.
- Admins get a camera mode to watch the event.

Always on:
- Fixed: in a big crowd, hits from players your PC only shows in simplified form were ignored. They count now
  (PvP still only if you have PvP on).
- The mod's own test tools now only run on servers that allow them.
- The code of this mod is on GitHub, see the README.

## 0.5.2
- Fixed: your FPS slowly went down the longer you played near a big crowd. Every time a player near you switched
  detail level, the cape physics got a bit more expensive. In a 1,000 player battle that was 45 FPS at the start and
  33 FPS after 8 minutes (and still falling). Now it stays at 46 FPS.
- The server can now turn on settings for boss drops and boss health for big groups. Nothing changes unless the
  server turns them on.

## 0.5.1
- Your game now reports its real frame rate to the server. Animals and monsters near several players get simulated by
  the player whose game runs smoothly, instead of whoever got there first. Before, a PC under heavy load could look
  "fine" to the server.

## 0.5.0
- First tester version.
