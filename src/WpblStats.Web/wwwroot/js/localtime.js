// The second piece of hand-authored script on this site, and like the first it is pure
// enhancement: every page is complete and correct without it (docs/agents/styling.md).
//
// Game times are rendered server-side as UTC, because they have to be: pages are
// output-cached on the data version, so one rendering of a page is served to everyone and
// no per-visitor timezone can come out of it (issue #63). The visitor's zone is knowable
// only in the visitor's browser, and there is no CSS for "restate this instant in the
// reader's own time". So the server ships the instant in a <time datetime> and this
// rewrites the text beside it.
//
// The format matches the server's deliberately — yyyy-mm-dd hh:mm AM/PM ZONE — so a
// schedule column reads the same whichever way it is rendered. Only the zone's own name
// varies in width ("EDT", but "GMT+5:30"), and the date and time before it stay aligned.
//
// No build step (docs/agents/styling.md) — this ships exactly as written.

(function () {
    "use strict";

    // A fixed locale, not the visitor's. Only the *zone* is theirs to decide: left to the
    // locale, an ar-SA visitor would get a Hijri year and an fa-IR one Arabic-Indic digits,
    // and a stat table's date column would stop matching every other date on an English
    // site. Omitting timeZone still resolves to the visitor's own — which is the one thing
    // being asked of Intl here.
    var formatter;
    try {
        formatter = new Intl.DateTimeFormat("en-CA", {
            year: "numeric", month: "2-digit", day: "2-digit",
            hour: "2-digit", minute: "2-digit", hour12: true,
            timeZoneName: "short"
        });
    } catch (error) {
        return; // No Intl, no localisation: the UTC the server rendered stands.
    }

    function localise(element) {
        var instant = new Date(element.getAttribute("datetime"));
        if (isNaN(instant.getTime())) return;

        var part = {};
        formatter.formatToParts(instant).forEach(function (piece) {
            part[piece.type] = piece.value;
        });

        // Every piece is needed, so a missing one means leaving the server's UTC alone
        // rather than writing "undefined" into the page.
        var pieces = ["year", "month", "day", "hour", "minute", "dayPeriod", "timeZoneName"];
        for (var i = 0; i < pieces.length; i++) {
            if (!part[pieces[i]]) return;
        }

        // Assembled from the parts rather than printed by the formatter: this column is
        // scanned and sorted as dates, and yyyy-mm-dd is the ordering the server already
        // renders, so it stays put whatever the visitor's locale would have preferred.
        //
        // Two corrections, both because the parts are the engine's and the shape is the
        // server's. hour12:true yields "0" at midnight in some engines rather than "12",
        // and the hour comes back unpadded in others despite the "2-digit" asked for —
        // the server pads, so a column of them stays a column. The day is already right
        // either way, so only the hour is touched.
        var hour = part.hour.replace(/^0+(?=\d)/, "");
        hour = hour === "0" ? "12" : hour;
        if (hour.length < 2) hour = "0" + hour;

        // "PM", as the server's invariant culture writes it — en-CA hands back "p.m." on
        // current ICU and "PM" on older, and the two renderings have to read alike.
        var dayPeriod = part.dayPeriod.replace(/[.\u202f\s]/g, "").toUpperCase();

        element.textContent =
            part.year + "-" + part.month + "-" + part.day + " " +
            hour + ":" + part.minute + " " + dayPeriod + " " + part.timeZoneName;
    }

    // Every <time> this site renders comes from the GameTime component and carries a full
    // instant, which is what makes the plain element selector safe. A <time> holding only
    // a date would gain a time of day and a zone here; if one is ever wanted, it needs
    // distinguishing in the markup before it is added.
    function localiseAll() {
        document.querySelectorAll("time[datetime]").forEach(localise);
    }

    localiseAll();

    // Enhanced navigation swaps the page's DOM without reloading this script, and the
    // swap is a diff against the server's markup — which puts the UTC text back. Every
    // enhanced load therefore needs re-localising.
    if (window.Blazor && typeof window.Blazor.addEventListener === "function") {
        window.Blazor.addEventListener("enhancedload", localiseAll);
    }
})();
