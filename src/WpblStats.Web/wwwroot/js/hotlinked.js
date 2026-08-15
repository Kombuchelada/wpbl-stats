// One of the two pieces of hand-authored script on this site, and it is pure enhancement:
// every page is complete and correct without it.
//
// Player portraits (issue #33) and club marks (issue #74) are hotlinked from the league's
// CDN, which means they can stop resolving at any moment — a referer rule, a reorganised
// media library, a CDN having a bad minute. CSS cannot restyle a failed <img>: the
// broken-image chrome is the browser's, drawn inside our reserved square, and no selector
// reaches it. So when one fails, swap it for the same tile the server renders for a player
// with no portrait or a club with no logo, and the page reads as designed rather than as
// broken.
//
// No build step (docs/agents/styling.md) — this ships exactly as written.

(function () {
    "use strict";

    // Each hotlinked image and the tile it falls back to: the class the empty state
    // carries, and what goes in it. Both read their text out of the image's own alt, so
    // there is no second attribute in the markup to keep in step with it.
    var kinds = [
        {
            className: "portrait",
            emptyClass: "portrait portrait-empty",
            // Her name, reduced to initials the way the server does it.
            text: function (alt) {
                return alt
                    .split(" ")
                    .filter(function (word) { return word.length > 0; })
                    .slice(0, 2)
                    .map(function (word) { return word[0].toUpperCase(); })
                    .join("");
            },
        },
        {
            className: "crest",
            emptyClass: "crest crest-empty",
            // Already the abbreviation the empty chip shows — the alt is there for this
            // and for the browser's own no-script rendering of a failed image.
            text: function (alt) { return alt; },
        },
    ];

    function replaceWithTile(image) {
        if (!image.classList) return;

        for (var i = 0; i < kinds.length; i++) {
            var kind = kinds[i];
            if (!image.classList.contains(kind.className)) continue;

            var tile = document.createElement("span");
            tile.className = kind.emptyClass;
            tile.setAttribute("aria-hidden", "true");
            tile.textContent = kind.text(image.alt || "");
            image.replaceWith(tile);
            return;
        }
    }

    // Capture phase: error events do not bubble, but they do capture, and one listener on
    // the document catches images that arrive later too — enhanced navigation replaces
    // the page's DOM without ever reloading this script.
    document.addEventListener("error", function (event) {
        if (event.target instanceof HTMLImageElement) replaceWithTile(event.target);
    }, true);

    // The one case the listener above cannot see: an image that already failed while this
    // script was still being fetched, on the very first page load.
    document.querySelectorAll("img.portrait, img.crest").forEach(function (image) {
        if (image.complete && image.naturalWidth === 0) replaceWithTile(image);
    });
})();
