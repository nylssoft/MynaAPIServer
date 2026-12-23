# Games API

The Skat, Backgammon, and Chess APIs power the bundled multiplayer games. They use game-specific login/session state and action models rather than the standard account API's `token` header. State can be read or long-polled, while game actions are submitted as JSON POST requests.

| Game | Route prefix | Main API patterns |
| --- | --- | --- |
| Skat | `/api/skat` | `GET state`, `model`, `result(s)`, `gamehistory`; `POST` game actions such as `newgame`, `bid`, `playcard`, and `collectstitch`; `GET longpollstate/{clientState}`. |
| Backgammon | `/api/backgammon` | `GET state`, `model`; `POST` actions such as `newgame`, `roll`, `move`, `skip`, and `giveup`; `GET longpollstate/{clientState}`. |
| Chess | `/api/chess` | Multiplayer: `GET state`, `model`; `POST` actions such as `newgame`, `place`, `endgame`, and `giveup`; `GET longpollstate/{clientState}`. |

Chess computer games run in the TsChess browser client and do not use server chess endpoints. The server chess API supports multiplayer only; its sessions, rules, clocks, and moves remain server-controlled.

Each game exposes its own login/logout and request/response models. A game's session is separate from the Myna account login. Multiplayer login returns a secret game ticket; clients must treat it as an opaque, case-sensitive credential and send it in the `ticket` header. New tickets contain 256 random bits encoded as unpadded base64url, not the former six-character format. Do not log or share tickets. Login responses are marked `no-store`; the Skat administrator session list shows player names and times without tickets.

### Skat history export

`GET /api/skat/gamehistories/export` requires an account token in the `token` header and the `skatadmin` role. It downloads a JSON array containing every saved multiplayer game history in database order; an empty table produces `[]`. Each history contains the original hands, skat, discards, contract labels or legacy contract text, ordered plays, and scores. Player names are replaced consistently within each game by `player1`, `player2`, and so on; identifiers are reassigned for every game and do not by themselves identify players across games. Database identifiers, session metadata, and card descriptions are omitted or blanked. A malformed or unrecognized history fails the export rather than returning an incomplete dataset; the server log identifies the record to investigate.

Histories may include passed-out, conceded, or accelerated games with incomplete play sequences. Bidding actions are not recorded, and stateless computer games are not saved to this table. The export can still be sensitive: deals and play patterns may allow re-identification, so restrict access and handling accordingly. Full hands and skat are for offline analysis only, not for providing hidden information to a live computer player.

Game sessions are held in server memory. Restarting the server clears active games and invalidates their tickets, so players must log in again. Existing game inactivity timeouts and logout behavior continue to apply; account logout does not itself revoke a game ticket.

Long polls check for a changed state once per second and return after up to 45 seconds if it does not change. Each server process allows 100 concurrent polls per game and 10 per client IP per game; excess requests return HTTP 429 with `Retry-After: 5`. Disconnected requests release their slots. Configure forwarded headers to trust only the actual proxy so the limit uses the real client IP; clients behind the same public IP share their allowance. These in-memory limits are per process, not shared across instances.

The stateless Skat and Backgammon computer-game APIs accept at most 2 MiB of base64-encoded state and 8 MiB after gzip decompression; their request bodies are limited to 3 MiB. State that exceeds a limit or cannot be decoded and parsed is rejected. These limits do not validate the game-state rules or prevent tampering. Skat state includes game history, so very long sessions may eventually reach a limit; start a new session if that happens. Server-generated state is subject to the same limits and is not returned if it could not be accepted on the next request.

Clients should use the existing bundled game client as the authoritative example for session handshakes, action payloads, and long-poll state handling. Game routes are implementation-specific and are not a stable third-party API contract; inspect the matching controller and model classes before building an independent client.

High-score endpoints are available under `/api/tetris/highscore`, `/api/tstetris/highscore`, `/api/arkanoid/highscore`, and `/api/bomb-runner/highscore` (`GET` to read and `POST` to submit). Bomb Runner entries require exactly three uppercase A-Z initials. The version endpoint is `GET /api/version`.
