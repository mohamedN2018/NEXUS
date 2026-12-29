# NEXUS for the portfolio website

Everything to add NEXUS as a project, in English and Arabic. The texts use the fields of the `Portfolio` model and its features.

## Before you publish

- **The GitHub address must be public.** Open `project_url` in a private browser window. If it says 404, leave `project_url` empty until the owner says that the repository is public.
- Ask the owner for `project_duration`. It is empty because it is not known here.

## Steps

1. Create one `Portfolio` entry for each language, both with the same `slug`, from `project.json` → `languages`.
2. `category`: use the existing one with the slug `platforms`.
3. `cover_image`: `images/<language>/cover.webp`.
4. Upload the other pictures of the language and put their addresses into `gallery_images`, in this order: home, ask, talks, blocklists, privacy, security, speed, usage, modes, home-dark, talks-dark.
5. Create the entries of `features` in their `order`. The icons are Bootstrap Icons.
6. Look at both pages, on a phone too, and check the Arabic one from right to left.

`role` and `pictures` (alternative texts) have no field in the model. Use them where the page has a place for them.

## Pictures

| File | Size |
|---|---|
| `cover.webp`, pages of the app | 1600 × 1000 |
| `card.webp` | 800 × 500 |
| `share.webp` | 1200 × 630, for links in social networks |
| `ask.webp` | The small question window on a plain background, 1600 × 1000 |
| `images/shield.png`, `images/logo.png` | Transparent. The shield fits light and dark pages, the full logo only dark ones |

The app is real, but the programs, sites and figures in the pictures are invented. Every picture of a page says "Sample data". Do not cut that off.

## Do not claim

- that NEXUS is a VPN, makes anyone anonymous, or replaces an antivirus program
- that it speeds up the internet or lowers the ping of games
- numbers of users, customers or downloads
- that the files are signed, as long as `project.json` does not say so
- names of the companies whose public lists it can download
