![VRC Avatar Refab: from VRChat to Somnium Space](docs/images/banner.png)

# VRC Avatar Refab

**From VRChat to Somnium Space.** A free Unity toolkit that brings the VRChat avatar you already love to Somnium Space, with its toggles, physics and in-game menu.

[**Add to ALCOM or VCC**](https://sirninty.github.io/vrc-avatar-refab/) · [**Download**](../../releases/latest) · [**User guide (PDF)**](docs/VRC%20Avatar%20Refab%20-%20User%20guide.pdf) · [**Report a problem**](../../issues/new/choose)

![Step 9 of the toolkit, with a green line that says Ready to upload and OK beside every limit](docs/images/final-check.png)

## Why it exists

More VRChat players are trying Somnium Space, especially now that Dreamport is here, and they want to bring their favorite avatars. Somnium's own Avatar Converter moves the meshes, bones and materials, but it leaves the toggles and the physics behind. An avatar with many outfits is also often over Somnium's limits. This toolkit takes care of both.

## What it does

**Quick setup** does nearly everything with one button, on a copy of your avatar. It only asks what it can't know, such as which clothes may go when there are too many triangles. The toggles, colors, physics and menu are then ready to try in Play mode.

The same work is also split into steps, so you can change the result or do it yourself:

| Step | What it does |
| --- | --- |
| Check VRChat parts | Connects the toggles from VRChat, and lists parts that only work there |
| 1. Add toggles | Makes toggles for accessories you added yourself |
| 2. Check the size | Shows what is over Somnium's limits, and cuts meshes you don't need |
| 3. Merge parts | Joins clothes, hair and accessories into a few meshes, and keeps their toggles |
| 4. Combine materials | Puts several materials into one |
| 5. Add physics | Rebuilds PhysBones with MagicaCloth 2 or Dynamic Bone |
| 6. Trim leftovers | Removes unused bones, and toggles that no longer do anything |
| 7. Build the menu | Makes the in-game menu, which you can try out in Play mode |
| 8. Lock materials | Locks Poiyomi materials, so they don't turn pink after the upload |
| 9. Final check | Compares the avatar with Somnium's limits before you upload |

![Step 7 of the toolkit, with the list of menu items](docs/images/build-the-menu.png)

## What you need

- A Somnium avatar project. The toolkit was made with Unity 6000.3 and Somnium SDK 3.2.2.
- The avatar's original VRChat project.
- Poiyomi for URP 10.0.21 or newer, or lilToon 2.3.2 or newer, whichever the avatar uses.
- For physics, MagicaCloth 2 or Dynamic Bone. Both are paid assets, and you only need one.

## Install

Save a backup of both projects first.

### With ALCOM or VCC

1. Open the [install page](https://sirninty.github.io/vrc-avatar-refab/) and press **Add to ALCOM or VCC**, or add this link to the repositories in your package manager: `https://sirninty.github.io/vrc-avatar-refab/index.json`
2. Add **PhysBone Exporter** to your **VRChat project**.
3. Add **VRC Avatar Refab** to your **Somnium project**. If it isn't in the list of projects yet, add it as an existing project first.

New versions then show up as updates. Somnium projects use Unity 6, so if VCC doesn't accept yours, use [ALCOM](https://vrc-get.anatawa12.com/alcom/) or the download below.

### With the download

1. Download the zip from [Releases](../../releases/latest) and unzip it.
2. In your **VRChat project**, import `PhysBone Exporter.unitypackage`.
3. In your **Somnium project**, import `VRC Avatar Refab (Release).unitypackage`.

## In short

1. In the VRChat project, open **Tools > PhysBone Exporter** and press **Export everything**.
2. In the Somnium project, import the package it saved, and convert the avatar with Somnium's Avatar Converter.
3. Open **Tools > VRC Avatar Refab**, pick the avatar and press **Set up this avatar**.

For the details, follow the [user guide](docs/VRC%20Avatar%20Refab%20-%20User%20guide.pdf). Both tools are in Unity's top menu, under **Tools**.

## What it can't do

- Contacts and constraints don't work in Somnium, and the toolkit can't rebuild them yet.
- Menu presets that change a whole outfit at once are lost. Step 7 can make sets of clothes that switch each other off.
- It has been tested on four avatars so far, so yours may bring up something new. If it does, please report it.

## Check the avatar's terms

Only convert avatars you have the right to use. Some sellers allow their avatars only in VRChat, or only as private uploads elsewhere. If the terms don't mention other platforms, ask the seller. Please don't attach avatar files to a report here.

## Report a problem

Import the Debug version from the [download](../../releases/latest). If you installed with ALCOM or VCC, remove VRC Avatar Refab there first. The Debug version works the same, but adds buttons that copy each result. Then [open a report](../../issues/new/choose) and paste the result into it.

## For developers

The source is in `VRC Avatar Refab/Editor` (Somnium project) and `PhysBone Exporter/Editor` (VRChat project). To build the packages, run `python3 tools/build-packages.py`. It needs only Python 3, and puts the packages in `build`. It also makes the packages for ALCOM and VCC in `docs`, which are offered to everyone once they are pushed.

## Credits

Made by SirNinty. The code was written with the help of AI (Claude by Anthropic), and tested in Unity and Somnium Space.

The toolkit was tested on these avatars. They belong to their creators and are not part of this download.

- Geralt: made with an avatar by [Daddy Okami](https://payhip.com/DaddyOkami)
- Rosalie: by [beaniebaby](https://beaniebaby.sellfy.store/avatars/)
- Shana: by [KILGORE](https://payhip.com/KILGORE)

Thanks also to:

- Shodah, the maker of AvatarForge, for tracing the bug that leaves the last menu page empty.
- [BlackStartx](https://github.com/BlackStartx/VRC-Gesture-Manager), whose Gesture Manager inspired the practice menu.

The character in the banner comes from the [Microsoft Rocketbox Avatar Library](https://github.com/microsoft/Microsoft-Rocketbox) (MIT License, Copyright (c) 2020 Microsoft).

## License

[MIT](LICENSE). This is an unofficial community tool. It is not made or endorsed by Somnium Space or VRChat. All product names belong to their owners.
