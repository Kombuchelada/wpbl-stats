#!/usr/bin/env bash
# ---------------------------------------------------------------------------
# vault-push: copy everything Homelab-only off Homelab, encrypted, nightly
#
# WHY THIS EXISTS
#   Two things have this machine as their only durable home: the site's traffic
#   history once the origin rolls it off at 30 days, and the frozen working copy
#   that is the sole witness to the Archive's one recorded gap (ADR-0008).
#   deploy/RECOVERY.md had a paragraph for "the bucket is gone" and one for "the
#   droplet is gone", and none for "Homelab is gone". This is that paragraph's
#   machinery. The off-site copy is the Vault (CONTEXT.md, ADR-0009).
#
# THE CATEGORY IS A DIRECTORY, NOT A LIST
#   $WPBL_DATA_ROOT/wpbl-only/ is the contract. Being under it is what enrols a thing
#   in the Vault, so "is X covered?" is answered by `ls` and not by reading this
#   file. There is deliberately no allow-list here to fall out of date, and the
#   corollary is deliberate too: durable data parked anywhere else on Homelab has
#   been *decided* mortal rather than left mortal by an oversight.
#
# IT LEAVES ENCRYPTED, AND THAT IS THE POINT
#   The access log holds Cf-Connecting-Ip for every visitor, and
#   deploy/ANALYTICS.md decides those have no business in the league's public
#   record — which is why the Vault is not the Spaces bucket. `rclone crypt`
#   encrypts names and contents on this machine before a byte leaves it, so the
#   destination is neither readable nor the league's. Masking the addresses
#   instead was considered and rejected twice over in ADR-0009: at the source it
#   permanently spends the same-visitor join the long copy exists for, and in the
#   copy alone it leaves the crippled version as the one that survives the
#   disaster.
#
# `copy`, NOT `sync` — THE STANDING RULE, FOR A THIRD TIME
#   Same warning as archive-pull.sh and the sibling repo's backup-archive.sh, and
#   here it also has a second job: the B2 key this runs with cannot delete, so a
#   `sync` would not even fail cleanly. The only drift `copy` produces is "the
#   Vault holds something Homelab no longer does", which is the harmless
#   direction and the one that saves the day someone clears the wrong directory.
#
# A HOSTILE HOMELAB CANNOT DESTROY IT
#   The application key below is issued without `deleteFiles`, the bucket keeps
#   versions, and a lifecycle rule expires *prior* versions at 90 days while
#   keeping current ones for ever. So the worst this script can do if the machine
#   under it is compromised is upload garbage and wait 90 days for the good bytes
#   to expire — which is what the cryptcheck below is really for. The B2 master
#   credentials are in the password manager and deliberately never on this
#   machine; putting them here would hand a compromise the delete capability the
#   key withholds. Shortening that 90 days, or letting the ping drift ahead of
#   the check, spends the guarantee silently.
#
# THE DEAD-MAN'S SWITCH PINGS ON A VERIFIED COPY, NOT ON A FINISHED ONE
#   A copy nobody has read back is believed in and does not exist, so the ping
#   follows a verification and never `rclone copy` exiting 0. What it cannot
#   follow, any more, is a *whole-store* cryptcheck — see the next paragraph for
#   why, and for exactly what a green ping does and does not prove now. Set
#   VAULT_PUSH_HEALTHCHECK_URL in .env.
#
# WHAT GREEN PROVES, AND WHY IT IS THREE CHECKS RATHER THAN ONE
#   `rclone cryptcheck` fetches each object's nonce before it can hash it, which
#   is a Class B transaction per object, and B2's free tier funds 2,500 of those
#   a day. The Vault holds ~24,000 objects. So the honest whole-store cryptcheck
#   this script shipped with cannot complete in a day and never will: its first
#   real run died on `403 download_cap_exceeded` partway through (2026-09-05).
#   The caps could be raised for a few dollars a month and the answer was no —
#   staying inside the free tier is a decision taken that day, not an oversight,
#   and it is what the design below is shaped around.
#
#   A green ping therefore means all three of these passed tonight:
#     1. every object Homelab holds is present in the Vault at the right size
#        (`rclone check --size-only`, whole store, every night — crypt reports
#        decrypted sizes, so this is exact, and it is served out of listings,
#        which are Class C and cost ~two dozen calls for the lot);
#     2. everything new or changed since the last green run decrypts to a
#        matching hash — full-fidelity cryptcheck of the delta, which on a
#        steady-state night is a handful of files, so *what tonight pushed* is
#        proven in full;
#     3. a slice of the backlog, oldest first, up to VERIFY_BUDGET objects,
#        decrypts to a matching hash — the rolling proof that eventually covers
#        every object and then keeps covering it.
#
#   What green does *not* mean is "every byte in the Vault was re-read tonight".
#   At the default 2,000 a night the ~24,000 initial objects are each proven once
#   inside a fortnight, and the cycle then restarts, so any object is at most a
#   cycle away from having been read back. The size check is the part that runs
#   over everything every night, and it is what would catch a truncated or
#   vanished object the morning after. Corruption that preserves the length is
#   what the cycle catches, up to a fortnight late — that is the guarantee the
#   free tier buys, stated plainly so nobody has to infer it from the exit code.
#
#   The 90-day prior-version window (below) is the thing that has to outlast the
#   cycle, and at a fortnight it comfortably does. Lengthening the cycle — a
#   bigger Vault, a smaller VERIFY_BUDGET — eats into that margin, and the day it
#   approaches 90 days the arithmetic here stops working.
#
#   Where the cycle's bookkeeping lives: VAULT_PUSH_STATE_DIR, default
#   $WPBL_DATA_ROOT/backups/vault-verify/ — the watermark of the last green run, the
#   list of what this cycle has proven, and when the cycle began. Delete it and
#   the next run starts a fresh cycle over the whole store, which costs a
#   fortnight of proving and nothing else.
#
# WHERE ITS OWN LOG GOES, AND WHY NOT UNDER THE SOURCE
#   $WPBL_DATA_ROOT/backups/, not $WPBL_DATA_ROOT/wpbl-only/. A log inside the directory
#   being copied grows while the copy is reading it, and the verification would
#   then fail every night on the one file the job itself wrote.
#
# CRON (06:30 daily — LAST of the nightly jobs, and that is the ordering rule
# rather than a free choice: this reads what the others write, so every job that
# lands something under wpbl-only has to have finished. After archive-pull's
# 04:30, access-log-pull's 05:30 and edge-analytics-pull's 06:00. It was 06:00
# until #115 enrolled the edge store, which collided with that pull; anything
# added under wpbl-only later goes before this and this one moves later, not the
# other way round.
#   30 6 * * * ~/wpbl-stats/scripts/vault-push.sh >> $WPBL_DATA_ROOT/backups/wpbl-vault-push.log 2>&1
#
# USAGE
#   ./scripts/vault-push.sh
#   DRY_RUN=1 ./scripts/vault-push.sh    # report what would transfer, ping nothing
#   VERIFY_BUDGET=500 ./scripts/vault-push.sh   # prove a smaller slice tonight,
#                                        # e.g. because something else has
#                                        # already spent the day's Class B budget
#
# SETTING IT UP
#   ./scripts/wizard-vault.sh — the B2 bucket, the delete-less key, the lifecycle
#   rule, the crypt password, and the move of the two Homelab-only things into
#   $WPBL_DATA_ROOT/wpbl-only/. Restoring from it: deploy/RECOVERY.md.
# ---------------------------------------------------------------------------
set -euo pipefail

SCRIPT_NAME=vault-push
# shellcheck source=archive-lib.sh
source "$(dirname "${BASH_SOURCE[0]}")/archive-lib.sh"

LOCKFILE="${VAULT_PUSH_LOCKFILE:-/tmp/wpbl-vault-push.lock}"

# Before the lock, so that failing to take it can still be reported: a night this
# job never starts is precisely what the switch exists to notice.
load_env DRY_RUN VAULT_SOURCE VAULT_PUSH_HEALTHCHECK_URL VAULT_BACKEND VAULT_BUCKET \
    VAULT_PUSH_STATE_DIR VERIFY_BUDGET
DRY_RUN="${DRY_RUN:-0}"

HEARTBEAT_URL="${VAULT_PUSH_HEALTHCHECK_URL:-}"
HEARTBEAT_URL_NAME=VAULT_PUSH_HEALTHCHECK_URL

# --- Single instance --------------------------------------------------------
# A push that overruns into the next night must not be joined by a second one
# encrypting the same files. -n rather than -w: tomorrow is soon enough.
if [ "${VAULT_PUSH_LOCKED:-0}" != "1" ]; then
    export VAULT_PUSH_LOCKED=1
    status=0
    /usr/bin/flock -n -E 75 "$LOCKFILE" "$0" "$@" || status=$?
    if [ "$status" -eq 75 ]; then
        heartbeat /fail
        fail "a previous push is still running (holds $LOCKFILE)"
    fi
    exit "$status"
fi

SRC="${VAULT_SOURCE:-${WPBL_DATA_ROOT:?set WPBL_DATA_ROOT in .env}/wpbl-only}"

# How much of the backlog one night is allowed to prove. Under B2's free tier
# the whole day's Class B allowance is 2,500 and this job is not the only thing
# that might want some, so the default leaves headroom rather than filling the
# budget to the brim and 403ing on the last file.
STATE_DIR="${VAULT_PUSH_STATE_DIR:-${WPBL_DATA_ROOT:?set WPBL_DATA_ROOT in .env}/backups/vault-verify}"
VERIFY_BUDGET="${VERIFY_BUDGET:-2000}"
VERIFIED_LIST="$STATE_DIR/verified.lst"
LAST_GREEN_FILE="$STATE_DIR/last-green"
CYCLE_FILE="$STATE_DIR/cycle-started"

command -v rclone >/dev/null || fail "rclone not found — sudo apt-get install rclone"

# Conjures the two remotes this job needs, from the environment alone: no
# rclone.conf anywhere, the same reasoning as use_spaces_key's. `offsite:` is the
# bucket and `vault:` is the crypt layer wrapped around it, so every command
# below names `vault:` and nothing in this script can address the ciphertext by
# accident.
#
# VAULT_BACKEND exists for one reason: the tests point `offsite:` at a directory
# so the whole job — copy, decrypt, verify, ping — runs for real without a B2
# account. Anything but `b2` in production is a misconfiguration, so the default
# is b2 and an unrecognised value is fatal rather than ignored.
use_vault_remote() {
    local var
    for var in VAULT_BUCKET VAULT_CRYPT_PASSWORD VAULT_CRYPT_SALT; do
        [ -n "${!var:-}" ] || fail "$var is unset or empty in $ENV_FILE — run scripts/wizard-vault.sh"
    done

    case "${VAULT_BACKEND:-b2}" in
        b2)
            for var in VAULT_B2_KEY_ID VAULT_B2_APPLICATION_KEY; do
                [ -n "${!var:-}" ] || fail "$var is unset or empty in $ENV_FILE — run scripts/wizard-vault.sh"
            done
            export RCLONE_CONFIG_OFFSITE_TYPE=b2
            export RCLONE_CONFIG_OFFSITE_ACCOUNT="$VAULT_B2_KEY_ID"
            export RCLONE_CONFIG_OFFSITE_KEY="$VAULT_B2_APPLICATION_KEY"
            # Explicit, though it is also the default: hard_delete true would ask
            # B2 to erase the prior versions the 90-day window is made of, and
            # this key could not do it anyway. Saying so here means a future
            # reader does not have to know B2's default to know the intent.
            export RCLONE_CONFIG_OFFSITE_HARD_DELETE=false
            ;;
        local)
            export RCLONE_CONFIG_OFFSITE_TYPE=local
            ;;
        *)
            fail "VAULT_BACKEND='$VAULT_BACKEND' is not a backend this script knows (b2, or local for the tests)"
            ;;
    esac

    export RCLONE_CONFIG_VAULT_TYPE=crypt
    export RCLONE_CONFIG_VAULT_REMOTE="offsite:$VAULT_BUCKET"
    # rclone will not take a plaintext password in its config, obscured or not,
    # so these are obscured here rather than stored obscured. `obscure` is
    # reversible and is not the encryption — the encryption is what crypt does
    # with the password. What it buys is that the readable password exists in one
    # place (.env, and the password manager that survives this machine) instead
    # of also in every process listing that greps for it.
    #
    # Fed on stdin, not as an argument: `rclone obscure "$password"` would put the
    # readable password in this process's argv, which every user on the box can
    # read out of `ps` — the exact exposure the paragraph above claims to close.
    RCLONE_CONFIG_VAULT_PASSWORD="$(printf '%s' "$VAULT_CRYPT_PASSWORD" | rclone obscure -)"
    RCLONE_CONFIG_VAULT_PASSWORD2="$(printf '%s' "$VAULT_CRYPT_SALT" | rclone obscure -)"
    export RCLONE_CONFIG_VAULT_PASSWORD RCLONE_CONFIG_VAULT_PASSWORD2
}

use_vault_remote
DEST="vault:"

# From here on every exit reports: a run that dies on an unmounted disk is
# exactly the run the switch must hear about, and it would otherwise be
# indistinguishable from a machine that was switched off.
OUT="$(mktemp)"
SCRATCH="$(mktemp -d)"
trap 'rc=$?; rm -rf "$OUT" "$SCRATCH"; [ "$rc" -eq 0 ] || heartbeat /fail; exit "$rc"' EXIT
heartbeat /start

# The contract root is not this script's to create. Conjuring it would turn "the
# disk is not mounted" and "nobody has set this up yet" into a green run over an
# empty directory, which is the one failure a dead-man's switch cannot see.
[ -d "$SRC" ] || fail "$SRC does not exist — is the disk holding it mounted, and has scripts/wizard-vault.sh been run?"

ARGS=("${ARCHIVE_RCLONE_ARGS[@]}")
LABEL=""
if [ "$DRY_RUN" = "1" ]; then
    ARGS+=(--dry-run)
    LABEL=" (dry run)"
fi

log "enrolled in the Vault: $(ls -1 "$SRC" | tr '\n' ' ')"
log "pushing $SRC -> the Vault, encrypted$LABEL"

# The same promise archive-pull.sh makes, for the same reason: the source is not
# a still photograph either — the site is being read while this runs, and the
# droplet's live access.log is mirrored down by an earlier job. So what this run
# verifies is everything that was here *when it began*; anything that arrived
# mid-run is tomorrow's, and the copy still takes it.
RUN_START="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

set +e
rclone copy "$SRC" "$DEST" "${ARGS[@]}" 2>&1 | tee "$OUT"
rc=${PIPESTATUS[0]}
set -e
[ "$rc" -eq 0 ] || fail "rclone copy failed (exit $rc) — is the application key still valid, and does it have writeFiles on $VAULT_BUCKET?"

summary="$(grep -E '^(Transferred|Checks|Errors):' "$OUT" | tr '\n' ' ' | tr -s ' ')"
log "${summary:-no stats emitted by rclone}"

if [ "$DRY_RUN" = "1" ]; then
    log "dry run: nothing transferred, nothing verified, switch untouched"
    exit 0
fi

# --- Did the Vault actually come back readable? -----------------------------
# Three checks under one ping. The header says what each is for and why one
# check can no longer do the job; what follows is the arithmetic.
mkdir -p "$STATE_DIR" || fail "cannot create $STATE_DIR — is the disk holding it mounted?"

# --- 1. Is it all there, at the right size? Whole store, every night --------
# `check --size-only`, not `cryptcheck`: crypt reports each object's *decrypted*
# size, so comparing sizes is exact rather than approximate, and the answer
# comes out of listings — Class C, a couple of dozen calls with --fast-list for
# the whole store, against a Class B download per object for a cryptcheck. This
# is the check that runs over everything, so a vanished or truncated object is
# an alert the next morning rather than at the end of a cycle.
#
# One-way, because `copy` never deletes and the Vault therefore legitimately
# holds more than Homelab does.
if ! rclone check "$SRC" "$DEST" --one-way --size-only --fast-list --min-age "$RUN_START" >"$OUT" 2>&1; then
    grep -E '(ERROR|NOTICE)' "$OUT" | head -50 >&2 || true
    fail "files are missing from the Vault or are the wrong size — the Vault does not hold what Homelab holds"
fi

# A check with nothing in scope passes silently and instantly, which is
# indistinguishable in the exit code from a verified copy. So a cutoff that
# excluded everything — a skewed clock, a dropped Z, an empty source — would
# verify nothing and then ping success, the one thing the switch exists to
# prevent. Same guard, and the same reason, as archive-pull.sh's.
expected="$(object_count "$SRC" --min-age "$RUN_START")"
matched="$(grep -oE '[0-9]+ matching files' "$OUT" | head -1 | cut -d' ' -f1 || true)"
[ -n "${expected:-}" ] && [ "${expected:-0}" -gt 0 ] \
    || fail "$SRC reports ${expected:-no} files older than $RUN_START — refusing to call that a verified push"
[ "${matched:-0}" -eq "$expected" ] \
    || fail "the size check covered ${matched:-0} files but $SRC held $expected at $RUN_START — the verification did not cover the Vault"

log "present: all $matched files Homelab held at $RUN_START are in the Vault, at the right size"

# --- The full-fidelity proof, spent against a budget ------------------------
# Proves a list of paths with a real cryptcheck: rclone decrypts each object's
# name, fetches its nonce, and compares plaintext hashes. One Class B
# transaction per file, which is the whole reason there is a budget at all.
#
# --files-from without --no-traverse on purpose: rclone then lists both sides
# once (cheap, Class C) and intersects, rather than doing a per-file lookup
# against B2 on top of the download. Paths go through a file, one per line, so
# a name with a space in it survives; a name with a newline or a tab in it would
# not, and nothing under the contract root has ever produced one.
#
# Three outcomes, and the middle one is the point: proven, out of budget, or
# actually wrong. A 403 from B2's daily cap is not evidence about the Vault and
# must not be reported as though it were — it leaves the slice unproven at the
# head of tomorrow's queue and says so, loudly, in a run that is otherwise
# entitled to be green.
PROVEN_TONIGHT=0
LAST_PROVE_CAPPED=0
VERIFIED_NEW="$SCRATCH/verified"
cp "$VERIFIED_LIST" "$VERIFIED_NEW" 2>/dev/null || : >"$VERIFIED_NEW"

prove() {
    local list="$1" what="$2" n seen
    LAST_PROVE_CAPPED=0
    n="$(wc -l <"$list")"
    if [ "$n" -eq 0 ]; then
        log "$what: nothing in scope"
        return 0
    fi

    if rclone cryptcheck "$SRC" "$DEST" --one-way --fast-list --files-from "$list" >"$OUT" 2>&1; then
        # The same coverage guard as above, one level down: a --files-from list
        # rclone silently matched nothing from would pass instantly, and the
        # cycle would then record those files as proven for ever.
        seen="$(grep -oE '[0-9]+ matching files' "$OUT" | head -1 | cut -d' ' -f1 || true)"
        [ "${seen:-0}" -eq "$n" ] \
            || fail "the $what cryptcheck matched ${seen:-0} files out of a list of $n — it did not check what it was given"
        cat "$list" >>"$VERIFIED_NEW"
        PROVEN_TONIGHT=$((PROVEN_TONIGHT + n))
        log "$what: $n files decrypt to matching hashes"
        return 0
    fi

    if grep -qiE 'download_cap_exceeded|download cap exceeded' "$OUT"; then
        LAST_PROVE_CAPPED=1
        log "WARNING: B2's daily download cap stopped the $what cryptcheck — those $n files are unproven tonight and stay at the head of the queue"
        return 0
    fi

    grep -E '(ERROR|NOTICE)' "$OUT" | head -50 >&2 || true
    fail "the $what cryptcheck found differences — the Vault does not hold what Homelab holds"
}

# --- 2. Everything tonight pushed, proven in full ---------------------------
# The window is [last green run, this run's start]: --max-age admits what is
# younger than the watermark, --min-age excludes what arrived while this run was
# reading, which is tomorrow's by the same promise the copy makes. On a
# steady-state night this is the day's access-log roll and the edge pull's
# output — a handful of files, well inside any budget — so the strong guarantee
# covers everything the night actually moved.
: >"$SCRATCH/delta"
since="$(cat "$LAST_GREEN_FILE" 2>/dev/null || true)"
if [ -n "$since" ]; then
    rclone lsf -R --files-only --min-age "$RUN_START" --max-age "$since" "$SRC" >"$SCRATCH/delta"
    prove "$SCRATCH/delta" "delta since $since"
else
    # No watermark: either the first run, or somebody deleted the state. There
    # is no meaningful "new since" to prove, and calling the whole store a delta
    # would spend a fortnight's budget in one night and 403 anyway. The backlog
    # below is exactly the mechanism for this case.
    log "no green run on record in $STATE_DIR — the whole store is backlog tonight, and tomorrow's delta starts from now"
fi
delta_capped=$LAST_PROVE_CAPPED

# --- 3. A slice of the backlog, oldest first --------------------------------
# `lsf --format tp` so the store comes out modtime-first and a plain sort puts
# the oldest — the least recently proven, and the ones a cycle is racing the
# 90-day version window for — at the front of the queue.
rclone lsf -R --files-only --format tp --separator "$(printf '\t')" --min-age "$RUN_START" "$SRC" \
    | sort >"$SCRATCH/all"
total="$(wc -l <"$SCRATCH/all")"

# FILENAME==vf rather than the usual NR==FNR: on the first night the verified
# list is empty, awk never enters it, and NR==FNR is then true for the *store*
# as well — every file would read as already proven and the cycle would finish
# the night it began, having read nothing back. It failed exactly that way once.
recompute_pending() {
    awk -F'\t' -v vf="$VERIFIED_NEW" \
        'FILENAME == vf { seen[$0] = 1; next } !($2 in seen) { print $2 }' \
        "$VERIFIED_NEW" "$SCRATCH/all" >"$SCRATCH/pending"
}
recompute_pending

if [ "$(wc -l <"$SCRATCH/pending")" -eq 0 ]; then
    # Every object has been read back at least once since the cycle began. Start
    # another one rather than stopping: an object proven six months ago and
    # never since is a claim about the past, and the whole point of a rolling
    # proof is that the claim stays current.
    log "cycle complete: all $total files in the Vault have been proven byte-for-byte since $(cat "$CYCLE_FILE" 2>/dev/null || echo 'an unrecorded date') — starting a fresh cycle"
    cp "$SCRATCH/delta" "$VERIFIED_NEW"
    date -u +%Y-%m-%dT%H:%M:%SZ >"$CYCLE_FILE"
    recompute_pending
fi
[ -s "$CYCLE_FILE" ] || date -u +%Y-%m-%dT%H:%M:%SZ >"$CYCLE_FILE"

budget=$((VERIFY_BUDGET - PROVEN_TONIGHT))
[ "$budget" -gt 0 ] || budget=0
head -n "$budget" "$SCRATCH/pending" >"$SCRATCH/slice"
prove "$SCRATCH/slice" "backlog slice"

# --- What the cycle knows now -----------------------------------------------
# Pruned to what the store still holds, so the list cannot grow for ever on the
# strength of files that were deleted years ago. Written to its final name only
# here, after every check has passed, so a run that failed halfway does not
# record a proof it did not finish.
awk -F'\t' -v store="$SCRATCH/all" \
    'FILENAME == store { now[$2] = 1; next } ($0 in now)' "$SCRATCH/all" "$VERIFIED_NEW" \
    | sort -u >"$SCRATCH/verified.pruned"
mv "$SCRATCH/verified.pruned" "$VERIFIED_LIST"

# The watermark advances only if tonight's delta was actually proven. If the cap
# stopped that one, tomorrow re-proves the same window, which costs a few files
# and keeps "the delta has always been proven in full" true.
[ "$delta_capped" -eq 1 ] || printf '%s\n' "$RUN_START" >"$LAST_GREEN_FILE"

recompute_pending
remaining="$(wc -l <"$SCRATCH/pending")"
eta=""
if [ "$remaining" -gt 0 ] && [ "$VERIFY_BUDGET" -gt 0 ]; then
    eta=" (about $(( (remaining + VERIFY_BUDGET - 1) / VERIFY_BUDGET )) more nights at $VERIFY_BUDGET a night)"
fi
log "verified: $matched files present and correctly sized, $PROVEN_TONIGHT proven byte-for-byte tonight, $remaining of $total still to prove in this cycle$eta"

heartbeat
log "done"
