// TEMPORARY, and never shipped: the design-review switcher. The server emits its
// manifest and this script only while the DesignReview flag is on (Development).
// It swaps the linked stylesheet set (variant) and layers a candidate palette on
// top by rewriting link hrefs from the manifest's fingerprinted URLs, persists
// the choice in localStorage, and re-applies after Blazor's enhanced navigation
// restores the server's links — the same obligation localtime.js documents.
// Deleted, along with the losing variants, when the design churn ends.

(function () {
    "use strict";

    var manifestElement = document.getElementById("design-review-manifest");
    if (!manifestElement) return;

    var manifest;
    try {
        manifest = JSON.parse(manifestElement.textContent);
    } catch (error) {
        return;
    }

    var KINDS = ["tokens", "fonts", "base", "layout", "components", "utilities"];

    function chosen() {
        var variant = localStorage.getItem("design-review-variant");
        return {
            variant: manifest.sets[variant] ? variant : "served",
            palette: localStorage.getItem("design-review-palette") || "",
            scheme: localStorage.getItem("design-review-scheme") || "auto"
        };
    }

    // Forcing a scheme from page script: the palettes are gated on a media query
    // the page cannot change, so this rewrites the dark blocks' conditions in the
    // CSSOM — "all" forces dark, "not all" forces light, and "auto" restores the
    // original condition. Safe to recognise by shape: the policy tests guarantee
    // the only media conditions in these sheets are min-width queries and the two
    // preference queries. The inline color-scheme keeps scrollbars and form
    // controls in step with the forced side.
    function forceScheme(scheme) {
        document.documentElement.style.colorScheme =
            scheme === "auto" ? "" : scheme;

        for (var s = 0; s < document.styleSheets.length; s++) {
            var rules;
            try { rules = document.styleSheets[s].cssRules; } catch (error) { continue; }
            if (!rules) continue;
            forceInRules(rules, scheme);
        }
    }

    function forceInRules(rules, scheme) {
        for (var i = 0; i < rules.length; i++) {
            var rule = rules[i];
            if (rule.cssRules && !(rule.media)) forceInRules(rule.cssRules, scheme);
            if (!rule.media) continue;
            var condition = rule.media.mediaText;
            var isDarkBlock = condition.indexOf("prefers-color-scheme: dark") >= 0 ||
                condition === "all" || condition === "not all";
            if (isDarkBlock) {
                rule.media.mediaText =
                    scheme === "dark" ? "all" :
                    scheme === "light" ? "not all" :
                    "(prefers-color-scheme: dark)";
            } else if (rule.cssRules) {
                forceInRules(rule.cssRules, scheme);
            }
        }
    }

    // The set links, keyed by which of the six files each one is. reset.css and the
    // scoped-CSS bundle never match and are never touched.
    function findLinks() {
        var byKind = {};
        document.querySelectorAll('link[rel="stylesheet"]').forEach(function (link) {
            var match = (link.getAttribute("href") || "").match(
                /\/css\/(?:variants\/[^/]+\/)?(tokens|fonts|base|layout|components|utilities)\./);
            if (match) byKind[match[1]] = link;
        });
        return byKind;
    }

    function apply() {
        var choice = chosen();
        var set = manifest.sets[choice.variant];
        var links = findLinks();
        var tokensLink = links.tokens;
        if (!tokensLink) return;

        KINDS.forEach(function (kind) {
            var url = set[kind];
            var link = links[kind];
            if (url) {
                if (link) {
                    if (link.getAttribute("href") !== url) link.setAttribute("href", url);
                } else {
                    // The served set has no fonts.css; entering a variant creates it.
                    link = document.createElement("link");
                    link.rel = "stylesheet";
                    link.href = url;
                    tokensLink.after(link);
                }
            } else if (link) {
                // Leaving a variant for the served set removes its fonts.css.
                link.remove();
            }
        });

        // The palette rides directly after tokens: same @layer, later in source
        // order, so its role assignments win in both light and dark.
        var paletteLink = document.getElementById("design-review-palette-css");
        var paletteUrl = choice.palette ? manifest.palettes[choice.palette] : null;
        if (paletteUrl) {
            if (!paletteLink) {
                paletteLink = document.createElement("link");
                paletteLink.id = "design-review-palette-css";
                paletteLink.rel = "stylesheet";
                tokensLink.after(paletteLink);
            }
            if (paletteLink.getAttribute("href") !== paletteUrl) paletteLink.setAttribute("href", paletteUrl);
        } else if (paletteLink) {
            paletteLink.remove();
        }

        forceScheme(choice.scheme);
        renderPanel(choice);
    }

    function renderPanel(choice) {
        var existing = document.getElementById("design-review-panel");
        if (existing) existing.remove();

        var panel = document.createElement("div");
        panel.id = "design-review-panel";
        panel.style.cssText =
            "position:fixed;inset-block-end:0.75rem;inset-inline-end:0.75rem;z-index:99;" +
            "display:flex;gap:0.5rem;align-items:center;padding:0.5rem 0.75rem;" +
            "background:rgba(24,24,27,0.92);color:#fafafa;border-radius:0.5rem;" +
            "font:12px/1.4 system-ui,sans-serif";

        panel.appendChild(picker("set", Object.keys(manifest.sets), choice.variant, "design-review-variant"));

        var paletteNames = Object.keys(manifest.palettes);
        if (paletteNames.length) {
            panel.appendChild(picker("palette", [""].concat(paletteNames), choice.palette, "design-review-palette"));
        }

        panel.appendChild(picker("scheme", ["auto", "light", "dark"], choice.scheme, "design-review-scheme"));

        document.body.appendChild(panel);
    }

    function picker(name, options, value, storageKey) {
        var label = document.createElement("label");
        label.style.cssText = "display:flex;gap:0.25rem;align-items:center";
        label.appendChild(document.createTextNode(name));

        var select = document.createElement("select");
        select.style.cssText = "font:inherit;background:#27272a;color:inherit;border:1px solid #52525b;border-radius:0.25rem";
        options.forEach(function (option) {
            var element = document.createElement("option");
            element.value = option;
            element.textContent = option === "" ? "(variant default)" : option;
            if (option === value) element.selected = true;
            select.appendChild(element);
        });
        select.addEventListener("change", function () {
            localStorage.setItem(storageKey, select.value);
            apply();
        });

        label.appendChild(select);
        return label;
    }

    apply();

    // A swapped-in stylesheet arrives after apply() has run, with its media
    // conditions as authored; re-force the scheme as each one loads. (load
    // doesn't bubble, so this listens in the capture phase.)
    window.addEventListener("load", function (event) {
        if (event.target && event.target.tagName === "LINK") forceScheme(chosen().scheme);
    }, true);

    // Enhanced navigation diffs against the server's markup, which restores the
    // served links and drops the panel; every enhanced load needs re-applying.
    if (window.Blazor && typeof window.Blazor.addEventListener === "function") {
        window.Blazor.addEventListener("enhancedload", apply);
    }
})();
