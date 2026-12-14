# Background gallery

Studio and the screenshot editor on both platforms use this same offline collection.
The original AI-generated artwork is packaged as 1254 x 1254 sRGB JPEGs in
`images/`, with separate 192 x 192 JPEGs in `thumbnails/` so opening the gallery
does not decode all the full-size images. The collection is under 4 MiB.

`catalog.json` defines the display order, names, and stable IDs. `studioFileName`
is `background-` plus the first 16 lowercase hex digits of the full-size JPEG's
SHA-256, then `.jpg`. Update it whenever image bytes change: Studio's existing
importer uses this name, allowing the gallery to recognize the selection after
undo, reopening, or transferring a project between platforms.

Windows links these files into `Backgrounds/` beside the executable and in
published packages. Both macOS targets copy this directory as a `backgrounds`
bundle resource. Studio imports the chosen full-size image into the project;
screenshot editors load it into the current document. Existing custom-image,
preview, and export behavior is unchanged. Gallery selection is intentionally
UI-only, like the existing image-background controls; no Agent API or project
format changes are needed.

`BackgroundGalleryTests` validates packaged assets, square dimensions, thumbnail
size, byte budget, content names, and portable Studio imports.
