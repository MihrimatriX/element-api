#!/bin/sh
# The keys volume of an older install belongs to root. Hand it to the app user, then drop root for good.
set -e
if [ "$(id -u)" = 0 ]; then
  mkdir -p /app/keys
  chown -R "$APP_UID:$APP_UID" /app/keys
  exec setpriv --reuid="$APP_UID" --regid="$APP_UID" --clear-groups --no-new-privs "$@"
fi
exec "$@"
