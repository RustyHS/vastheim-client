# Changelog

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
