# Omarchy Media Writer for Windows

Writes [Omarchy](https://omarchy.org/) to a USB drive, from Windows. This is an unofficial port of [Omarchy Media Writer](https://github.com/TheLinuxITGuy/omarchy-media-writer) by TheLinuxITGuy, which runs on Linux only.

Pick your hardware, plug in a drive and press Write. The app downloads the image, checks it against the SHA-256 that omarchy.org publishes, writes it, and reads the whole thing back to make sure it matches.

It is a single file, `OmarchyMediaWriter.exe`, with nothing to install. It needs 64-bit Windows 10 (1903 or newer) or Windows 11.

Still being tested: so far it has only written to virtual disks, not to a real USB stick.

## What it does

- Lists every Omarchy edition, straight from omarchy.org.
- Resumes interrupted downloads, and reuses an image that is already in your Downloads folder.
- Writes any `.iso` or `.img` you already have.
- Restores a written drive to plain exFAT storage.
- Follows the light or dark setting of Windows. To use the colors of an Omarchy theme, copy its `colors.toml` to `%APPDATA%\omarchy-media-writer`.

## What is different from the Linux version

- External hard disks are hidden until you ask for them, and never chosen for you, so a backup disk isn't erased by mistake.
- Windows asks for permission when the writing starts. The rest of the app runs without administrator rights.

## Build

Run `build.cmd`. It uses the C# compiler that comes with Windows, and puts the app in `dist`. `build.cmd test` runs the tests.

## Command line

```
OmarchyMediaWriter IMAGE.iso         open the window ready to write IMAGE.iso
OmarchyMediaWriter --list-editions   print the editions found on omarchy.org
OmarchyMediaWriter --list-drives     print the drives that can be written to
```

To try it without a USB drive, set `OMW_INCLUDE_VHD=1` and mounted virtual disks are listed too.

MIT licensed, like the original.
