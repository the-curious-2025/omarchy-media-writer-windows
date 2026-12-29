<div align="center">

# Omarchy Media Writer for Windows

**Coming from Windows? Make your Omarchy USB drive right here.**

[![Build](https://github.com/the-curious-2025/omarchy-media-writer-windows/actions/workflows/build.yml/badge.svg)](https://github.com/the-curious-2025/omarchy-media-writer-windows/actions/workflows/build.yml)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-E68E0D?labelColor=121212)
![One file, no install](https://img.shields.io/badge/one%20file-no%20install-E68E0D?labelColor=121212)
![MIT license](https://img.shields.io/badge/license-MIT-E68E0D?labelColor=121212)

<img src="screenshots/home.png" width="560" alt="The first screen: choose your hardware">

</div>

Think Rufus, but only for [Omarchy](https://omarchy.org/). Pick your hardware, plug in a USB drive and press Write. There is no image to hunt for and there are no settings to get wrong.

This is an unofficial Windows port of [Omarchy Media Writer](https://github.com/TheLinuxITGuy/omarchy-media-writer) by TheLinuxITGuy, which runs on Linux only. The idea and the flow are theirs.

> [!NOTE]
> Still being tested. It has written a real USB stick, but starting a computer from one hasn't been confirmed yet.

## How it works

1. **Download.** The list of editions comes straight from omarchy.org. If the download gets cut off, it picks up where it stopped.
2. **Check.** The image is compared with the SHA-256 that omarchy.org publishes.
3. **Write.** Windows asks for your permission, and the image goes onto the drive. When it's done, the drive is called OMARCHY.
4. **Verify.** Everything is read back from the drive and compared, so "ready" means it was really checked.

<div align="center">
<img src="screenshots/writing.png" width="460" alt="Writing a drive, with speed and time left">
</div>

It can also write any other `.iso` or `.img` that is meant to be copied to a drive as is, which covers most Linux distros. Windows installers aren't like that, so use Rufus for those. When you're done with a drive, **Restore a drive** turns it back into plain storage.

## It tries hard not to erase the wrong thing

- External hard disks are hidden until you ask for them, and never chosen for you.
- The disk Windows runs from is never offered.
- Just before writing, it checks again that the drive is still the one you picked.
- If another program has a file open on the drive, it stops before touching anything.
- The partition table is written last, after the rest was verified. A half-written drive never passes for a good one.
- Only the part that writes to the drive gets administrator rights. The window and the downloads run as you.

## It looks like Omarchy

Square corners, a monospace font, thin lines and the logo in blocks. All 24 themes that come with Omarchy are built in. Press **T** and move through the list to try them on. If you made your own, put its `colors.toml` in `%APPDATA%\omarchy-media-writer` and it joins the list.

You can do everything from the keyboard: arrows to move, Enter to select, Esc to go back.

| Catppuccin | Gruvbox | Hackerman |
|:---:|:---:|:---:|
| ![Catppuccin](screenshots/themes/catppuccin.png) | ![Gruvbox](screenshots/themes/gruvbox.png) | ![Hackerman](screenshots/themes/hackerman.png) |
| **Matte Black** | **Rose Pine** | **Lumon** |
| ![Matte Black](screenshots/themes/matte-black.png) | ![Rose Pine](screenshots/themes/rose-pine.png) | ![Lumon](screenshots/themes/lumon.png) |

## Get it

Download `OmarchyMediaWriter.exe` from the [latest release](https://github.com/the-curious-2025/omarchy-media-writer-windows/releases/latest) and open it. There is nothing to install. You need 64-bit Windows 10 (1903 or newer) or Windows 11.

The app isn't signed, so Windows may warn you the first time. Choose **More info**, then **Run anyway**.

To build it yourself, clone the repo and run `build.cmd`. It uses the C# compiler that already comes with Windows, and the app lands in `dist`.

## If something goes wrong

| What you see | What to do |
|---|---|
| Your USB drive isn't listed | Some sticks and all USB SSDs call themselves hard disks. Turn on **Show external hard disks** and check the name and size |
| "Another program is using the drive" | Close files and folder windows that are open on it, then try again |
| "Your internet filter seems to block this download" | Get the image another way and put it in your Downloads folder under its original name. The app will check it and use it |
| Windows offers to format the drive when it's done | Choose Cancel. Windows just can't read what is on it |
| The computer won't boot from the drive | Pick the USB drive in the boot menu, and try turning Secure Boot off |

<details>
<summary>Command line and testing</summary>

```
OmarchyMediaWriter IMAGE.iso         open the window ready to write IMAGE.iso
OmarchyMediaWriter --list-editions   print the editions found on omarchy.org
OmarchyMediaWriter --list-drives     print the drives that can be written to
```

`build.cmd test` runs the tests. To try the app without a USB drive, set `OMW_INCLUDE_VHD=1` and mounted virtual disks are listed too.

</details>

## License

MIT, like the original. The logo and the theme colors come from [Omarchy](https://github.com/basecamp/omarchy), also MIT ([notice](LICENSE-omarchy)). This project is not affiliated with Omarchy.
