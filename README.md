Pickles Playlist  Editor Guide<img width="1299" height="1083" alt="preview" src="https://github.com/user-attachments/assets/348accc9-0067-4893-be72-68a28b20a5bf" />

Created by Solona 
Guide written by Cat with Keyboard 
(Who the heck thought that was a good idea?) 

BACKUP YOUR DJ MOD BEFORE USING THIS EDITOR!  I AM NOT RESPONSIBLE FOR ANY CORRUPTION OF FILES OR LOSS OF DATA!

Tired of hearing ads and talking over the music at your venues? Become a mare dj! This program gives you drag and drop addition of new songs to your dj mod. It automatically encodes from mp3, ogg, flac and m4a to scd, imports to your mod and refreshes it. Or you can import from youtube directly. The program will optionally automatically normalize volume, saving you a step in audacity. You can shuffle, sort and organize your songs, with aid of automatic song length and beats per minute detection. Playback your scd files directly in the program without booting the game. You can also put your own pictures on the DJ table and the laptop.


You'll need a dj mod first. There are a few publicaly available ones. The original dj mod by pickles is available in this discord server: https://discord.gg/7BhHanDqd8

This program makes it easy to drag and drop your favorite songs into your mod of choice.

Setup
1) Download and run the exe in the releases link. https://github.com/solona-m/Pickles-Playlist-Editor/releases/latest/download/PicklesPlaylistEditor-win-Setup.exe
a.	NOTE: Windows is pissy about non-commercial software. You may need to click more info and run anyway on the smartscreen filter.

2) That setup exe is the only thing you need to download. When setup completes, the program launches. You can also launch it from your start menu.
a.	The installer bundles .NET and the Windows App Runtime; no separate .NET install is required.
b.	The program needs 64-bit Windows 10 or 11, like the game itself.
c.	If your PC doesn't have Microsoft's WebView2 runtime yet (some Windows 10 PCs), setup installs it for you first.

3)	(optional) if you don't want to reload the mod after every change, open penumbra. Click the settings tab at top left. Expand Advanced. Check Enable HTTP API.

Getting started
The program will detect and automatically configure itself for DJ Pickles dj mod (the original one!), thunderdome and yue's dj mod. Using another dj mod, or if you aren't seeing any songs, open settings and browse to your dj mod directory then set your replaced filename. 
DJ Pickles Mod uses sound/bpmloop.scd as the baseline scd. Thunderdome uses sound/dam.scd. [Yue's + Lu's] Dj uses sound/lolo.scd. The program may hang for a little bit after you change these settings, depending on how many songs you have. Be patient.
The default songs that come with thunderdome are recorded in an unsupported encoding, so bpm detection and playback on them are not supported, but will work for new songs you add. If the program is taking a long time to load, you can delete the default thunderdome playlists.

Understanding the Top Buttons

0) Add Songs - lets you add songs from your computer or youtube (you can also drag/drop)
1)	NEW Playlist - Allows you to add new playlists
2)	DELETE:   will allow you to delete any checked marked songs or playlists
WARNING THIS CAN NOT BE UNDONE!!!
3)	Shuffle: as it says, it will shuffle selected songs or playlists around more randomly
4)	Sort: will sort the songs by beats per minute, musical key or name, or alternate fast and slow songs
5)	PLAY:   This will allow you to play the selected songs back to hear them.
6)	PAUSE: Pause the selected song
7)	STOP: will stop playing song,
8)	PREVIOUS: will go back 1 song
9)	NEXT: will skip ahead one song
10)	SETTINGS: will allow you to locate the directory of your mod if you aren't using pickles dj mod, set the scd being replaced, disable normalization of songs on import and optionally, reorganize your scds so they're all stored in folders named for each playlist with the file name as the song name (backup your mod before you press this!)
11)	MERGE: combines two playlists into one, discarding any duplicate songs
12)	DANCES: adds a dance you already have installed in Penumbra to your VFX mod, preparing the animation so it reacts to the music
13)	PICTURES: puts your own pictures on the DJ table and the laptop (see below)
14)	LOAD QUEUE: makes a new playlist from a queue you saved in Cue-cumber (Pickles Playback). Each song is copied into the new playlist, so deleting it later never touches the original. A summary lists any song that couldn't be found.

Blend it
Right-click a playlist and choose "Blend it" to mix every 3 songs of it, in order, into one blend each, saved in a new playlist named "<playlist> Blends". It uses the Blend pane's mix settings. Change how many songs go in each mix (2 to 10) in Settings, under Blend. A single song left over at the end joins the last mix.

Adding Playlists
1)	Click on “NEW” on the top left of the screen. 
This will open a new pop-up window 
2)	On the top line, type the name of the Playlist you wish to create or add songs to.
3)	The Editor keeps track of all the playlists, songs, and the length of time for each set so you know exactly how long each run is.  Simply click on the PLUS icon on the side to expand or collapse the playlist
a.	When importing songs, the “OFF” setting is already added automatically so no need to add one in manually
4)	Deleting songs or playlists are easy. Simply click the box to the side of the playlist or song, then click delete. 
WARNING THIS CAN NOT BE UNDONE!!!

Adding Songs only
1) Click the add songs button and choose from my computer. Select the song or songs to import. It is recommended to do about 20 at a time.
a)	Songs will be volume normalized by default on import, but you can disable this in settings.
2)	Another way to add songs is to select and drag the song MP3 or .ogg files and drop them into the playlist of your choice. Remember to either put the songs 1st into the file folder you store you songs for the mod, or to use .ogg songs so it doesn’t create a new folder /.ogg wherever you imported from. The songs also DO NOT loop!
a.	NOTE: Any changes to the songs or playlists in game with effect the songs in the playlist. (Example: changing the names of the playlist/song in the mod in game or deleting a song will show up in the editor after a refresh.  A forced refresh can be done by clicking “NEW” and then backing out again.
How to Shuffle Song Order
3)	To Shuffle the songs order as they will appear in the mod pack, start by checking the box next to the playlist. 
 
Once the desired playlist is selected, simply click the “SHUFFLE” button at the top, and the songs with shuffle around.  
a.	NOTE: at this time, the Playlist will be deselected after every shuffle and will need to be selected again for another shuffle.
b. WARNING: If your playlist disappears after shuffle or any operation, don't panic. Just reboot the app. They will be back.

Sort
Sort by BPM (Beats per minute) will shift all the songs between either highest to lowest BPM or from lowest to highest BPM.  This allows for a smoother transition between songs without a sudden shift in tempo, if so desired.

Alternate Fast/Slow does the opposite: instead of running straight up or down, it interleaves the two ends of the BPM range — fastest, slowest, second fastest, second slowest, and so on — so the set keeps swinging between peaks and breathers rather than climbing once and staying there.  A playlist of 85, 95, 105, 120, 128, 140, 150 BPM comes out as 150, 85, 140, 95, 128, 105, 120.  Clicking it again flips which end it opens on, giving you 85, 150, 95, 140, 105, 128, 120.  Any song whose BPM could not be detected is placed at the end rather than mixed in.

Sort by Key orders the songs by their detected musical key, which helps you avoid clashing transitions between back to back songs.  Like Sort by BPM, clicking it again reverses the order.

Energy
Each song gets an energy score from 1 (calmest) to 10 (most intense), shown in its name as [E1] to [E10] just before the BPM: "Title [E7] (128 BPM) [8A Am] (00:03:45)". The score comes from six measurements of the middle of the song, in order of weight: loudness, how many beats and hits it has, how bright it sounds, how punchy the low end is, how steady its loudness is, and the BPM. It is relative to your own library: a song's score says where it sits among the songs in your mod, so the same song can score differently in someone else's mod. Tags are only written once at least 10 songs are measured and about 90% of the library has been analysed (Compute Stats runs this in the background; the summary says how far it has got).

Tags are only ever added, never changed, by imports, Compute Stats and the settings refresh, so a song keeps its score as the library grows and your own edits stay put. To update the scores against the library as it is now, right-click songs or playlists and choose "Re-rank energy". It replaces a tag at the end of the name (before the BPM) and adds one where there is none. A tag you have put somewhere else in a name by hand is left alone and counted in the summary. Turn off "Energy" under Show In Song Names in Settings to stop new tags; existing tags stay, and energy is still measured.

Before you update: the Pickles Playback (Cue-cumber) plugin must be on a version that understands energy tags before you run an editor build that writes them, or the plugin will read "[E7]" as part of the song title. Going back to an older editor build after tags are written leaves the tags in the names; older builds do not remove them, and an older build's Organize may treat "[E7]" as part of the title.

Search filters
Click in the search box to open the filter panel below it; press Esc or click somewhere else (the playlists, for example) to close it. The panel shows Key, Energy and BPM side by side, and scrolls sideways if the window is too narrow for all three; Reset, under BPM, clears them all. Drag the BPM range slider (or type Min and Max) to show only songs in that tempo range; tick "Include half/double time" to also catch songs at half or double the tempo (a 65 BPM song matches 120–130). Click a key on the Camelot wheel to show songs in that key and its compatible keys (its neighbours on the wheel and its relative major/minor); click the same key again to clear it. Filters work together with the search text, and playlists with matching songs open automatically. Songs whose BPM or key hasn't been worked out yet are hidden while a BPM or key filter is on, unless you tick "Show songs with no BPM/key yet". Drag the Energy range slider (or type Min and Max, 1 to 10) to show only songs in that energy range. The energy filter reads the [E#] tag in a song's name, so a song only counts once it is tagged: see Energy above for when that happens (imports, Compute Stats and the settings refresh add tags once at least 10 songs are measured and about 90% of the library is analysed, and "Re-rank energy" updates them). Songs with no tag yet are hidden while an energy range is set, unless you tick "Show songs with no energy yet". While the panel is closed, the active filters show as chips beside the search box; click a chip to remove it. Filters reset when the app restarts, and songs imported while a filter is on only appear if they match it.

Table Pictures

Click PICTURES to put your own artwork on the DJ table. There are three spots:

* The table panel — the glowing sign on the front of the booth, the bit the crowd is looking at. 440 x 289.
* The laptop screen — what is on the laptop in front of you. 656 x 387.
* The laptop lid badge — the round logo on the back of the laptop lid, where the stock mod has a Dell badge. 196 x 196.

DJ Pickles V6.43 adds a V6 booth (the Venue Setup stages and Street Sessions booths), with two more spots:

* The big screen — the wide screen on the front of the V6 booth. 2048 x 512. It only shows in game while "v6 Custom Screen" is set to On in Penumbra, which replaces the animated front screens with your picture. One picture covers every V6 stage and booth. If your picture is already squashed to 2:1 the way the mod's own instructions say, pick Stretch.
* The V6 laptop screen — 816 x 460, the same laptop on every Venue Setup stage and 11 of the 15 Street Sessions booths. The mod plays an animated feed over the laptop screen on its Venue Setup stages and Street Sessions booths; applying a picture switches the feed off wherever this laptop is used (an animation plays in its place), and "Put the original back" brings it back.

Both V6 spots also play animations (GIF, animated WebP or PNG, or a short clip): up to 112 frames on the laptop and 64 on the big screen, all packed into one 1024 x 1024 texture, so the more frames an animation has, the smaller each one is drawn. Longer animations are thinned to fit, and still pictures replace the animation.

Drop a picture onto one of the previews, or use the button underneath. The sizes above are what the game actually shows, so a huge photo gets scaled down to fit — a 4000 pixel wide photo will look softer in game than it does on your screen, and there is nothing to be done about that beyond picking a picture that still reads small. Fill crops the picture to fit the shape, Whole shows all of it with black bars, and Stretch squashes it to fit.

Nothing is written to your mod until you press Apply. The preview shows the real compressed result rather than a flattering version of it, so if it looks like mush in the preview it will look like mush in game.

Put the original back does what it says. The first time you change a picture, the editor keeps a pristine copy of the untouched texture outside your mod folder (in your AppData, not in the mod, so it never ends up inside a .pmp you export). That copy is what Restore puts back, so you can change your mind later even if you have long since forgotten what was there. If you update the mod, the editor notices the file changed and takes a fresh copy rather than overwriting your update.

These pictures live in your VFX mod, which is usually NOT the same mod as your music. The mod is named at the top of the window, and if it has guessed wrong click Change and pick from the list. Only mods that actually have a DJ table are offered. It works with DJ Pickles and DJ Solona; Thunderdome has the laptop but not the table panel.

One thing worth knowing: the table picture is shared by all four table sizes (Lala, Small, Medium and Tall), because they all use the same texture file. Changing it changes every size at once.

Animated GIFs work on the table panel, and so do animated WebP and APNG files and short MP4 or WebM clips (only the first 10 seconds of a clip is used, at up to 30 frames a second). The game can't play any of these, so the editor does what DJ Moon Base does by hand: every frame becomes its own texture, and the table effect shows each one in turn on a loop at the animation's own speed. An animation with more frames than the surface allows is thinned to fit and keeps its loop length. On the Pickles table each frame is a small texture of just the panel, about 0.35 MB; on other tables each frame is a full copy of the table texture, about 1 to 1.5 MB. The card tells you the total before you press Apply. On a mod whose author already animated the table (like DJ Moon Base), your animation replaces theirs, and it can have at most as many frames as theirs. On DJ Pickles the laptop screen animates too, each frame a small texture of just the screen (about 0.7 MB). There the table takes up to 32 frames and the laptop up to 16 (other tables keep 48), and each can be put back on its own. On mods where the laptop can't be animated (DJ Moon Base and DJ Solona among them, for now), it takes the first frame as a still; the lid badge always does. Put the original back removes that animation completely. Its backup is kept under the mod's folder name, so if you rename an animated mod's folder the editor can no longer undo it and you'll need to reinstall the mod to change the table.

AI-likelihood score (optional, off by default). Turn it on in Settings to get an estimate, per song, of how likely it is to be AI-generated: songs scoring over 50% get a "Possibly AI" tag, and 70% or more a "Likely AI" tag, with the score in the tooltip, and a Sort by AI likelihood option. It is SONICS, a machine-learning classifier that runs on your own computer; it is not generative AI, and your songs never leave your computer. Turning it on downloads about 315 MB once (the model and an audio decoder). Scores are worked out in the background for your whole library when you turn it on and again for new songs whenever you add some, at low priority so the game stays smooth. It is an estimate, not proof. Songs whose tags, or their original file's tags, say they were made with Suno or Udio get a red "Certainly AI" tag (100%), whatever the model's score. Artist and album now also come from mp3, m4a, flac and wav imports. For songs imported earlier, Backfill tags from folder (right-click) finds their original mp3, m4a, flac or wav files by name, subfolders included, and adds their artist, album and Suno/Udio tags; it matches by file name, so songs renamed and then organized won't be found. The ONNX Runtime it uses (part of the Windows App SDK) can emit Windows diagnostic events: one start-up event (its version and process details) when it starts, and none after that, because the app switches them off before loading the model. No audio or song information is part of them.

Song names from tags. New imports are named "Title - Artist" from the song file's tags, the order Cue-cumber reads; songs without a title tag keep the file name, and a name another song in the playlist already has falls back to the file name too. Turn it off in Settings (Name new songs from their tags). The converted song file now keeps a cleaned title, artist and album (and nothing else) inside it, so the names travel with the mod. For songs already in a playlist, right-click a playlist or songs and pick Rename from tags: it shows how many songs would change, with examples, and keeps the BPM, key, energy and length parts of each name. Songs with no usable title tag, or whose new name another song already has, keep theirs. Cue-cumber queues, saved queues and hand-set energy follow song names, so renamed songs drop out of them. Rename and save tags into the songs also writes the title, artist and album into the song files, without re-encoding the audio; the originals are backed up first to "Pickles Playlist Editor backups\song-files" at the root of the local drive with the most free space (or %LocalAppData%\PicklesPlaylistEditor\backups when no drive can take it), in a folder named for the mod and the date and time. To undo, copy the dated folder's contents back over the mod folder before moving or renaming playlists. Game songs and older imports that can't take tags are left as they are.

Look up artists. For songs named with only a title, right-click a playlist or songs and pick Look up artists. Each song is matched by audio fingerprint on AcoustID (acoustid.org): the app makes a fingerprint of the song with the bundled Chromaprint fpcalc and sends only that fingerprint and the song's length, never the audio, song names or files. It asks before the first lookup. A song gets an artist only when a recording matches its fingerprint closely, that recording's title agrees with the song's title, and exactly one artist fits; mashups, songs that match several artists or none, and songs whose title already names the artist keep their names, and the summary counts each kind. Answers are remembered per song file, so running it again asks only about new songs. Before anything changes it shows how many songs would be renamed "Title - Artist", with examples; the BPM, key, energy and length parts stay. Rename and save artist into the songs also writes the artist into the song files, without re-encoding; the originals are backed up first, as with Rename from tags, and the list of renames is saved next to the dated backup folder as a .renames.txt file. Cue-cumber queues, saved queues and hand-set energy follow song names, so renamed songs drop out of them.

Third-party components and licenses: see THIRD-PARTY-NOTICES.md.

Thanks to 0ceal0t for VFXEditor: https://github.com/0ceal0t/Dalamud-VFXEditor. Thanks to Meo for finding the fixed_position flag which was the missing piece to enable stereo and for the new baseline scd settings.

If you need help, please join https://discord.gg/cY7eN5k7sc and post in the #help channel. If you get an error with a callstack a screenshot would be very helpful.
