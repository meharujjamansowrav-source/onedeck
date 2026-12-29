# OneDeck

A Windows app that keeps several browser profiles in one window, each with its own logins, extensions and VPN. It drives the Chrome, Edge or Brave already on the PC.

- `src/`: the app (C#, WPF, .NET Framework 4.8)
- `build.ps1`: builds `OneDeck.exe` with the compiler that ships with Windows
- `site/`: the download page

Gmail sync needs a Google OAuth client of type Desktop app. Its JSON file is not part of this repository.
