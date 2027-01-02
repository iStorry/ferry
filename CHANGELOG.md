# Changelog

## 0.1.0

Search, which was the Browser, has tabs and sessions. Ferry can start with Windows, keeps the PC awake while it downloads, and lets you
choose what is downloaded next. Every page and window has a new, simpler look.

- Every page starts with its name, with what finds something on it beside that. What belongs together is the rows of one
  card, each with an icon at its start. A card that fills up is a file as far as it has come, or a video as far as it
  has played; what is paused is filled in grey.
- A problem is a coral icon and words, and what waits an amber icon, in place of a whole card in that colour. How full
  the server's disk and memory are, and how far its setup has come, are slim lines.
- Buttons, boxes and spacing are on one scale on every page. Progress glides, a button gives way as it is pressed, and
  what is chosen fades in. An album's picture grows into its page, and pictures fade in as they are read. None of it
  moves with Windows' animation effects off.
- How fast and how much is left is in large type at the top of the sidebar, on every page, while there is something in
  the queue; in a small window it is at the top of Downloads. Pause all and Resume all are under Ctrl+K and in the tray
  icon's menu. The tabs over the list of downloads, the graph of the last minute and the free space bar are gone.
- Ctrl+K opens the box for links, commands and search in the middle of the window, in place of the one in the title bar.
  Add, beside Downloads, opens it too.
- Plugins are on tiles with their switch, and a plugin opens in place of the list. Finding a setting lists the matches
  on the page, and numbers have a button for less and for more.
- The window that plays videos and shows pictures has its controls under the picture, and over it only in full screen.
  It has a Download button (D). The arrows at the picture's sides are gone: the buttons under it do the same.
- The first start, the server's setup, the lock screen and the dialogs follow the same look. A link that can't be read
  says what to do about it, and an error no longer shows the source of a site's page.
- The albums' cards on Search are a quarter larger, and so are the files in an album. How many albums are hidden for
  their size is at the end of the line over them.
- Click a file's name, or press Enter on it, to open it on a page of its own, in place of the panel at the side. Esc,
  Alt+Left or the mouse's back button goes back. On every page that has one, the button back stays as the
  page scrolls. Ctrl or Shift with a click selects several, as before.
- The Browser is called Search. Over its albums are the site's other lists, such as its most viewed, when its plugin has
  any; a list may be of files by themselves, which open and download as an album does.
- Search has tabs, listed under it in the sidebar on every page. Ctrl+click, a middle click or Open in new tab on an
  album opens it in a tab behind the one you are in, and each tab keeps its place, filters and selection. Ctrl+T opens a
  tab, Ctrl+W closes one, Ctrl+Shift+T brings it back, Ctrl+Tab and Ctrl+1 to Ctrl+9 go from one to another.
- A session is a set of tabs; start another to look into something else. The Tabs page (Ctrl+Shift+A) shows a
  session's tabs as cards, to find, reorder, or drag to another session.
- Tabs and sessions go when Ferry quits, unless you keep a session. A kept one is written to this PC (its links, their
  albums' names and its searches) and readable in Ferry's folder until you delete it.
- Several album links pasted at once open in a tab each, in place of one after another.
- The tabs and sessions are new and haven't been used for real yet.
- Waiting files can be moved in the queue: Download next, Move up, Move down and Move to the end in a file's menu, or
  Alt with Home, Up, Down and End. With several files selected, the bar has Download next. In server mode the server's
  queue is moved, for every PC connected to it. An aria2 or Download Station queue keeps its own order.
- Up next shows files in the order they will be downloaded in, also one that was paused and resumed.
- Settings, Start with Windows starts Ferry when you sign in, in the notification area without its window. With App lock
  on, it waits in the taskbar for the PIN. It is off unless you turn it on, and uninstalling takes it away.
- While files download to this PC or come over from the server, the PC doesn't go to sleep by itself; the screen still
  turns off. Settings, Stay awake while downloading turns this off.
- Server files, in the sidebar once a server is set up, shows the files on your server, a folder at a time, over SFTP.
  Videos and pictures open from there without being downloaded first, with the folder's others before and after them, and
  any file can be brought to this PC over several connections. It works wherever downloads run, and only reads: nothing on
  the server can be changed from there. A file that stopped part way carries on when you download it again, also after a
  restart. One that has come goes off the list at once, and its row in the folder keeps a tick until Ferry closes.
- A file brought here from Server files is checked against the server's copy with SHA-256. One that doesn't match comes
  over once more, and isn't kept if it still doesn't. A server without sha256sum or shasum can't say; the tick's tip
  tells which it was.
- A video on the server can be played smaller, for a slow line: Quality under the picture (Q) has 1080p, 720p, 480p and
  360p, as far as they are smaller than the video. The server's ffmpeg makes it smaller as it plays, and nothing is saved
  there. Skipping takes a moment, as the server starts again from that point. Videos whose sound or picture the window
  can't play are converted the same way. Without ffmpeg on the server there is only the original.
- Connections to the server are quantum-safe where the server's SSH can (OpenSSH 8.9 or newer), and prefer AES-256. Once
  a server has connected that way, Ferry doesn't connect to it any other way. With an older server, or this PC's own
  OpenSSH in place of the one in Ferry's installer, it connects as before, and Server files and Server Support say so.
- An http link is downloaded over https where its site has it. Where it doesn't, and for ftp, the file says it isn't
  encrypted, also before you add it. Settings, Unencrypted links can refuse those instead.
- Server Support can keep finished files encrypted on the server (Encrypt finished files), so that only this PC can open
  them. They are decrypted as they come over, and open from Server files too, in their original quality. It is off unless
  you turn it on. Key backup there saves the key to a file under a password, and restores it on this PC or another:
  without one, losing this PC means losing the files still on the server.
- Ferry's first full release, so the versions before it, which only hear of full ones, offer it too. Who runs a
  pre-release from now on hears of newer pre-releases as well.
- The bar for selected files no longer says "All finished" about files whose size isn't known yet.
- A connection that goes quiet in the middle of a video stream, or while an FTP server is asked something, is given up
  after a minute and tried again, in place of waiting for ever.
- Watched albums are still checked after a site took too long to answer once; before, checking stopped until the agent
  started again.
- An installed plugin that fails as it starts no longer keeps the server's agent from starting.
- The Library's spinner no longer stays on when a check is replaced by another.

## 0.0.7 (pre-release)

Fixes to the window that plays videos and shows pictures, and to going through albums on the Browser page.

- The window that plays videos and shows pictures opens where it was last closed, on the same screen and at the same size.
- Its volume slider can be dragged and clicked again; only the keys and the mute button worked.
- On the Browser page, Left and Right go to the album before or after wherever the focus is in the window: with a
  file clicked or selected, and after coming back with Alt+Tab. Shift or Ctrl with them still moves among the files, and
  a box with text in it keeps them.
- Going quickly from album to album no longer logs an error for each file picture that was still waiting to be read.

## 0.0.6 (pre-release)

The window that plays videos and shows pictures from the Browser goes through albums, and plays one after another.

- Left and Right go to the album before or after, as they do on the Browser page, wherever the focus is in the window,
  and after Alt+Tab too. Page Up and Page Down (or P and N) go to the video or picture before or after in the album.
  Its bar's buttons go to the albums beside it.
- The window keeps its page open from file to file and album to album: the next one shows in place, and full screen,
  the volume and the speed stay as they are.
- Its own controls: play and pause, a bar to skip along with the time under the pointer and what has been read, the
  one before and after, volume, speed (0.25× to 3×), play again and again, picture in picture and full screen.
- Autoplay: at the end of a video the next one plays after five seconds, with a card to play it now or stay. At the
  end of an album a card offers the next album.
- A video opened again carries on where it was left, while Ferry runs. The volume, speed, autoplay and repeat are kept
  for next time.
- Pictures: a slideshow (S), and actual size (Z, or a click), moved about by dragging.
- Keys: Space or K to play or pause, J and L to skip 10 seconds, Shift with Left or Right 5 seconds, 0 to 9 for that
  tenth of the video, Up and Down for the volume, M to mute, < and > for the speed, F for full screen, I for picture in
  picture, A for autoplay, R to repeat, ? for all of them. Escape leaves full screen, else closes.
- The next video or picture is asked for while one shows, and a picture is read ahead, so going on is quicker.

The player page has been tried in a browser with a stand-in for Ferry; the window itself has not yet been used against a
real site.

## 0.0.5 (pre-release)

On the Browser page, videos and pictures can be watched and looked at without downloading them.

- A video's tile has a play button, a picture's a view button, beside its download button; a double click does the same.
  It opens in a window of its own, which goes to the one before and after among the page's videos and pictures (the
  buttons in its bar, Page Up and Page Down, and Left and Right for pictures). Escape closes it.
- A video starts at once and can be skipped through: only the part being watched is fetched.
- The bytes come through your server, so the site sees the address it does for downloads, or straight to this PC,
  which is faster. Settings, Behaviour, "Videos and pictures in the Browser" (`FERRY_MEDIA_ROUTE`: `server` or `pc`)
  chooses; the window switches for what is open. Through the server needs its SSH to pass connections on
  (`AllowTcpForwarding`), as a check for a person does.
- An address the site gives runs out after a while; one that has is asked for again, and the video goes on.
- What a window plays: MP4, MOV, WebM, and Matroska with the codecs of those; JPEG, PNG, GIF, WebP, AVIF and BMP. A
  file in a format it can't play says so in the window.
- For plugin writers: nothing to add. The file's address is what `ResolveAsync` gives, as for a download. The contract's
  number stays 1.

It has been built and tested against a made-up site, and not yet used against a real one.

## 0.0.4 (pre-release)

On the Browser page, going through albums with Left and Right keeps going.

- An album opened from its card that can't be read stays open, as its name and cover with why it couldn't be read, in
  place of going back to the albums. Left and Right go on to the albums beside it, and going back finds the albums where
  they were.
- Left and Right work again after switching to another window and back with Alt+Tab.

It has been built, and not yet used.

## 0.0.3 (pre-release)

On the Browser page, with an album open that was opened from its card, Left and Right go to the album before and after
it, in the order the cards show.

- The album after the one you open is read ahead, so going on to it is quick; near the last card, the next page of albums
  is read too.
- A key held down goes one album only, so the site isn't asked for every album passed.
- A control that uses the arrows keeps them: the file grid, the find box, the kinds.

It has been built, and not yet used.

## 0.0.2 (pre-release)

A site's check for a person is shown to the person. Some sites put a check before their pages that only a person in a
browser can pass: a picture of characters to type, say. A plugin can now tell Ferry so, and never answers one itself.

- On the Browser page, the site's own page opens in a window, reached through your server, so the site sees the address
  its pages are then read from. You pass the check; Ferry types nothing. The window closes when the site has let you
  through, and what you asked for is read again.
- One window at a time. A check you close without passing is left alone for half a minute.
- Away from the Browser page (a watched album, a file in the queue) nothing is shown, and the failure says what to do.
- It needs your server's SSH to pass connections on (`AllowTcpForwarding`, on unless a host turned it off) and Microsoft
  Edge WebView2, which comes with Windows 11.
- For plugin writers: `StageException.Check` and `ICheckedPlugin`, in docs/writing-plugins.md. The contract's number
  stays 1, so packages made for 0.0.1 still load.

The window and the tunnel behind it were built and tested in parts, and have not yet been used against a real site.

## 0.0.1 (pre-release)

The first public version of Ferry: a download manager for Windows, with sixteen plugins that come with it, Server Support
for downloading on a Linux server of your own, and plugins people install.
