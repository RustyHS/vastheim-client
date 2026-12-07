# Changelog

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
