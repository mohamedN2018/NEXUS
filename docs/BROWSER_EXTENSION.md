# The Chrome extension

It blocks ads and lists the requests of Chrome in the NEXUS window. The same folder works in Microsoft Edge, from `edge://extensions`: NEXUS registers its helper for both browsers, for your user only. [How to turn it on](USER-GUIDE.md#ad-blocker-and-requests-of-chrome). Code: `browser-extension/`.

## How it blocks

| Step | How |
|---|---|
| Requests to ad and tracking servers | Rules that Chrome itself applies (`declarativeNetRequest`). The extension does not have to see the request for this |
| Empty places and ads that a site delivers itself | Style rules hide the elements that the lists name |
| New windows with ads | A tab that a page opened and that goes to a listed ad site is closed |
| Ads in YouTube videos | Removes the ad entries from the answer of the player, and presses **Skip** if one still appears |

Lists: EasyList, Liste AR (Arabic sites), EasyPrivacy, HaGeZi Pro and HaGeZi Popups. They are renewed once a day. A list that is broken or much too short is not used, and the old one stays. Lines that Chrome cannot express are left out. Code from a list is never run.

## Permissions

| Permission | What for |
|---|---|
| Access to all sites, `scripting` | Block requests and hide elements on every site |
| `declarativeNetRequest` | Hand the blocking rules to Chrome |
| `webRequest` | List requests in NEXUS and count what was blocked. It only watches |
| `webNavigation`, `tabs` | Notice windows that a page opened, show the site and the number in the small window of the extension |
| `storage`, `unlimitedStorage` | Keep the rules and your switches in Chrome |
| `alarms` | Look once an hour whether a list is older than a day |
| `nativeMessaging` | Pass the list of requests to NEXUS on this PC |

Chrome describes this as "Read and change all your data on all websites". A blocker that hides elements cannot work with less. What the extension really does with it:

- It reads the names of classes and ids of page elements, to know which style rules are needed. This stays in Chrome.
- It reads no text, passwords, form fields or cookies.
- NEXUS gets addresses without the part after "?", and numbers. Nothing goes to anybody else.
- It contacts only the sources of the lists: `easylist.to`, `easylist-downloads.adblockplus.org` and `raw.githubusercontent.com`.
- It does not run in incognito windows.

## What it cannot do

- **Ads that look like content**, for example a paid post in a social network, or a sponsor inside a video, often stay.
- **Video ads change.** YouTube works against blockers. Ads can come back, or a video can stop, until the lists or the extension follow.
- Some sites ask you to turn the blocker off or do not work with it. Turn it off for that site in the small window of the extension.
- It covers Chrome. For other browsers and programs there are the [lists for the whole PC](SECURITY_CENTER.md#blocklists), which know only names of sites and cannot hide elements.

## Tests

`node build/extension-test.mjs` starts a separate Chrome with an empty profile and a small server on this PC. With `--off` the same pages open without blocking, to compare.
