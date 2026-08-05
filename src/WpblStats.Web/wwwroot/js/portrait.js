// The one piece of hand-authored script on this site, and it is pure enhancement:
// every page is complete and correct without it.
//
// Player portraits are hotlinked from the league's CDN (issue #33), which means they can
// stop resolving at any moment — a referer rule, a reorganised media library, a CDN
// having a bad minute. CSS cannot restyle a failed <img>: the broken-image chrome is the
// browser's, drawn inside our reserved square, and no selector reaches it. So when one
// fails, swap it for the same initials tile the server renders for a player who has no
// portrait at all, and the page reads as designed rather than as broken.
//
// No build step (docs/agents/styling.md) — this ships exactly as written.

(function () {
    "use strict";

    function replaceWithInitials(image) {
        if (!image.classList || !image.classList.contains("portrait")) return;

        // The alt text is her name, which is where the initials come from: one source for
        // both, and no extra attribute in the markup to keep in step with it.
        var initials = (image.alt || "")
            .split(" ")
            .filter(function (word) { return word.length > 0; })
            .slice(0, 2)
            .map(function (word) { return word[0].toUpperCase(); })
            .join("");

        var tile = document.createElement("span");
        tile.className = "portrait portrait-empty";
        tile.setAttribute("aria-hidden", "true");
        tile.textContent = initials;
        image.replaceWith(tile);
    }

    // Capture phase: error events do not bubble, but they do capture, and one listener on
    // the document catches portraits that arrive later too — enhanced navigation replaces
    // the page's DOM without ever reloading this script.
    document.addEventListener("error", function (event) {
        if (event.target instanceof HTMLImageElement) replaceWithInitials(event.target);
    }, true);

    // The one case the listener above cannot see: an image that already failed while this
    // script was still being fetched, on the very first page load.
    document.querySelectorAll("img.portrait").forEach(function (image) {
        if (image.complete && image.naturalWidth === 0) replaceWithInitials(image);
    });
})();
