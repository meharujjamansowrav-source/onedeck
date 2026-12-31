# OneDeck

A Windows app that keeps several browser profiles in one window, each with its own logins, extensions and VPN. It drives the Chrome, Edge or Brave already on the PC. Each profile has a switch that closes it to free memory, and a tag that shows when it was last worked in or how many days are left until it is due again.

- `src/`: the app (C#, WPF, .NET Framework 4.8)
- `build.ps1`: builds `OneDeck.exe` with the compiler that ships with Windows
- `site/`: the download page

Gmail sync needs a Google OAuth client of type Desktop app. The app on the download page has OneDeck's own client built in. To build with yours, run `build.ps1 -Client <file.json>`.
