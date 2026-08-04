#!/usr/bin/env bash
# Regenerate the tf-sync managed block in .env from terraform outputs: the three
# scoped Spaces keys plus the bucket coordinates they authenticate against.
# Touches nothing outside the markers; safe to re-run after a key rotation.
#
# The .env this writes is the developer's. The droplet's root-owned env file is
# populated from the same outputs by hand — copying two secrets across a trust
# boundary is deliberately a human step.
set -euo pipefail
umask 077
cd "$(dirname "$0")/.."

BEGIN="# >>> tf-sync managed — do not edit, regenerate with scripts/tf-sync.sh >>>"
END="# <<< tf-sync managed <<<"

# Read each output into a variable of its own and check it. `set -e` does not
# fire for a command substitution inside an assignment, so building the block
# in one printf would write an empty secret into .env without a murmur.
tf() {
  local value
  if ! value=$(terraform -chdir=terraform output -raw "$1" 2>/dev/null) || [ -z "$value" ]; then
    echo "tf-sync: terraform output '$1' is missing or empty; refusing to write .env" >&2
    exit 1
  fi
  printf '%s' "$value"
}

bucket=$(tf archive_bucket)
region=$(tf archive_region)
endpoint=$(tf archive_endpoint)
capture_id=$(tf capture_spaces_access_key_id)
capture_secret=$(tf capture_spaces_secret_key)
ingest_id=$(tf ingest_spaces_access_key_id)
ingest_secret=$(tf ingest_spaces_secret_key)
homelab_id=$(tf homelab_spaces_access_key_id)
homelab_secret=$(tf homelab_spaces_secret_key)

block=$(printf '%s\nARCHIVE_BUCKET=%s\nARCHIVE_REGION=%s\nARCHIVE_ENDPOINT=%s\nCAPTURE_SPACES_ACCESS_KEY_ID=%s\nCAPTURE_SPACES_SECRET_KEY=%s\nINGEST_SPACES_ACCESS_KEY_ID=%s\nINGEST_SPACES_SECRET_KEY=%s\nHOMELAB_SPACES_ACCESS_KEY_ID=%s\nHOMELAB_SPACES_SECRET_KEY=%s\n%s' \
  "$BEGIN" "$bucket" "$region" "$endpoint" \
  "$capture_id" "$capture_secret" "$ingest_id" "$ingest_secret" \
  "$homelab_id" "$homelab_secret" "$END")

touch .env
if grep -qF -- "$BEGIN" .env; then
  # The block goes through the environment, not -v: awk expands backslash
  # escapes in -v assignments, and these are secrets we must not reshape.
  block="$block" awk -v begin="$BEGIN" -v end="$END" '
    $0 == begin { inblock = 1; print ENVIRON["block"]; next }
    $0 == end   { inblock = 0; next }
    !inblock    { print }
  ' .env > .env.tmp && mv .env.tmp .env
else
  printf '\n%s\n' "$block" >> .env
fi
chmod 600 .env
echo "Synced Archive bucket coordinates and all three scoped Spaces keys into .env."
