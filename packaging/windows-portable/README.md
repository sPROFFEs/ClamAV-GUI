# ClamAV-GUI portable Windows x64 review build

Extract the entire package to a writable folder and run **Launch.cmd**. Keep the App, Engine and launcher together. The launcher sets the engine search path and stores GUI data in the adjacent Data folder. Launching the executable directly uses the normal application data location.

The App folder includes the .NET runtime and GUI libraries. The Engine folder contains ClamAV 1.5.5 runtime files and signature databases. Update signatures from the GUI before scanning. Network shares require an active connection and appropriate permissions. If the GUI selects another engine, choose the Engine folder in Settings.

This is an unofficial, unsigned review build. The original project and license are credited in the source package. ClamAV licenses are in Engine/COPYING and Engine/COPYING.txt. The corresponding ClamAV source archive is in ClamAV-Source. See the source package for the GUI source and change summary.

Portable mode does not isolate operating-system integrations such as scheduled tasks or startup registration. Leave those options disabled when reviewing if you want to avoid system-level changes.
