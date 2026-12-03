#!/usr/bin/env python3
"""Post a capture video to a Discord channel while the work continues.

The gateway only delivers a reply's attachments at the end of the turn, so a
long capture run has nothing to show until it finishes. This posts the file
directly through the Discord REST API with the bot token the gateway already
uses, which makes the run visible while the agent keeps working.

    python3 scripts/post_video.py <channel_id> <file> [caption]

The token is read from the gateway's own environment file and never printed.
The channel id is the one the gateway routes this turn to, so the post lands in
the same conversation the turn came from.
"""

import argparse
import json
import mimetypes
import os
import sys
import urllib.error
import urllib.request
import uuid
from pathlib import Path

API = "https://discord.com/api/v10"


def read_token():
    """Return the Discord bot token the gateway is configured with."""
    home = Path(os.environ.get("HERMES_HOME", Path.home() / ".hermes"))
    env_path = home / ".env"
    if not env_path.exists():
        raise SystemExit(f"no gateway env file at {env_path}")
    for line in env_path.read_text(errors="replace").splitlines():
        line = line.strip()
        if line.startswith("DISCORD_BOT_TOKEN="):
            value = line.split("=", 1)[1].strip().strip('"').strip("'")
            if value:
                return value
    raise SystemExit("DISCORD_BOT_TOKEN is not set in the gateway env file")


def upload(channel_id, token, path, caption):
    """Send one multipart message carrying the file and its caption."""
    boundary = uuid.uuid4().hex
    mime = mimetypes.guess_type(path.name)[0] or "application/octet-stream"
    body = bytearray()

    def field(name, value):
        body.extend(f"--{boundary}\r\n".encode())
        body.extend(f'Content-Disposition: form-data; name="{name}"\r\n\r\n'.encode())
        body.extend(f"{value}\r\n".encode())

    field("payload_json", json.dumps({"content": caption[:1900]} if caption else {}))
    body.extend(f"--{boundary}\r\n".encode())
    body.extend(
        f'Content-Disposition: form-data; name="files[0]"; filename="{path.name}"\r\n'.encode()
    )
    body.extend(f"Content-Type: {mime}\r\n\r\n".encode())
    body.extend(path.read_bytes())
    body.extend(f"\r\n--{boundary}--\r\n".encode())

    request = urllib.request.Request(
        f"{API}/channels/{channel_id}/messages",
        data=bytes(body),
        headers={
            "Authorization": f"Bot {token}",
            "Content-Type": f"multipart/form-data; boundary={boundary}",
            "User-Agent": "DanceLabCapture/1.0",
        },
        method="POST",
    )
    with urllib.request.urlopen(request, timeout=180) as response:
        return json.loads(response.read().decode("utf-8") or "{}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("channel_id")
    parser.add_argument("file")
    parser.add_argument("caption", nargs="?", default="")
    args = parser.parse_args()

    path = Path(args.file)
    if not path.exists():
        raise SystemExit(f"no such file: {path}")
    size = path.stat().st_size
    if size == 0:
        raise SystemExit(f"file is empty: {path}")
    if size > 20 * 1024 * 1024:
        raise SystemExit(f"file is {size} bytes, over the 20 MB attachment cap")

    token = read_token()
    try:
        result = upload(args.channel_id, token, path, args.caption)
    except urllib.error.HTTPError as error:
        detail = error.read().decode("utf-8", "replace")[:400]
        raise SystemExit(f"discord rejected the upload: HTTP {error.code} {detail}")

    print(f"posted {path.name} ({size} bytes) as message {result.get('id')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
