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
#   `rclone cryptcheck` decrypts the remote's names and compares hashes, so a
#   green ping means "the Vault provably holds what Homelab holds", not "rclone
#   exited 0". That distinction is the whole alarm: a copy nobody has read back
#   is believed in and does not exist. Set VAULT_PUSH_HEALTHCHECK_URL in .env.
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
load_env DRY_RUN VAULT_SOURCE VAULT_PUSH_HEALTHCHECK_URL VAULT_BACKEND VAULT_BUCKET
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

SRC="${VAULT_SOURCE:-$WPBL_DATA_ROOT/wpbl-only}"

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
trap 'rc=$?; rm -f "$OUT"; [ "$rc" -eq 0 ] || heartbeat /fail; exit "$rc"' EXIT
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
# cryptcheck rather than check: it decrypts the remote's file names and compares
# the plaintext hashes, so it proves the Vault can be *read back*, not merely
# that some bytes of the right length are sitting in a bucket. One-way, because
# `copy` never deletes and the Vault therefore legitimately holds more than
# Homelab does.
if ! rclone cryptcheck "$SRC" "$DEST" --one-way --min-age "$RUN_START" >"$OUT" 2>&1; then
    grep -E '(ERROR|NOTICE)' "$OUT" | head -50 >&2 || true
    fail "cryptcheck found differences — the Vault does not hold what Homelab holds"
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
    || fail "the check covered ${matched:-0} files but $SRC held $expected at $RUN_START — the verification did not cover the Vault"

log "verified: all $matched files Homelab held at $RUN_START are in the Vault and decrypt to matching hashes"

heartbeat
log "done"
