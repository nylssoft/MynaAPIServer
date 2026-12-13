# Documents and Contacts API

Document listing, management, upload, and contact endpoints require the signed-in user's login token in the `token` request header. The download endpoint permits requests without a token only for public files; family files require a signed-in user with the `family` role, and owner-only files require their owner. Folder sharing does not retroactively change existing files or subfolders.

## Documents

| Method | Path | Purpose |
| --- | --- | --- |
| `POST` | `/api/document/volume` | Create or retrieve the user's document volume; JSON string body with its name. |
| `GET` | `/api/document/items` | Get the volume, its path, and direct children. |
| `GET` | `/api/document/items/{id}` | Get a folder/item's path and direct children. |
| `POST` | `/api/document/folder/{id}` | Create a folder in the parent; JSON string body with its name. |
| `POST` | `/api/document/upload/{id}` | Upload a file to a parent folder using multipart form fields `document-file` (file) and `overwrite` (boolean). |
| `POST` | `/api/document/create-markdown/{id}` | Create a Markdown document without overwriting an existing sibling, using multipart fields `document-file`, `markdown-encrypted`, and `markdown-access-role`. |
| `GET` | `/api/document/download/{id}` | Download a file by item ID. |
| `PUT` | `/api/document/item/{id}` | Rename an item; JSON string body with the new name. |
| `PUT` | `/api/document/items/{id}` | Move the JSON array of item IDs into the destination folder identified by `id`. |
| `DELETE` | `/api/document/items/{id}` | Delete the JSON array of item IDs from the folder identified by `id`. |
| `PUT` | `/api/document/folder/{id}/accessrole` | Set a folder's access role; JSON string body. Use the role names supported by the deployment. |
| `PUT` | `/api/document/updatemarkdown/{id}` | Replace an owned shared Markdown file with a JSON string (up to 1,048,576 UTF-16 code units). |
| `PUT` | `/api/document/updatemarkdown-encrypted/{id}` | Replace an owned private Markdown file with encrypted bytes in multipart `document-file` (28 to 4,194,332 bytes). |

List results are `ItemModel` objects with `id`, `parentId`, `name`, `size`, `type`, `children`, and `accessRole`. Uploads use multipart form data, not a JSON file body. To create Markdown without overwriting, use the create-markdown route and set `markdown-encrypted` to true for private folders or false for shared folders; `markdown-access-role` must match the folder role (empty for private). The server verifies the folder visibility, rejects an existing sibling name with `ERROR_DOCUMENT_NAME_EXISTS` (409), and permits empty shared content. Creation serializes its collision check and insert against concurrent database writes; ordinary uploads retain their existing duplicate-name behavior and can subsequently add duplicates, including when a previously started upload writes after creation. A lost response can leave the outcome unknown; refresh the folder before retrying. The API enforces file-size, title-length, and storage-quota limits. The server stores uploaded bytes as-is; clients must encrypt private files before uploading. Markdown replacement preserves the item ID, name, parent, and access role, enforces ownership and quota, and rejects a mismatch between the endpoint and the item’s actual access role. The private endpoint accepts the existing client format (12-byte IV followed by AES-GCM ciphertext and 16-byte tag); the server cannot verify encryption or plaintext length. Shared Markdown is stored as UTF-8 plaintext. Folder sharing changes remain restricted to `usermanager`.

## Contacts

Contacts are stored as one client-provided encoded string. The client should encrypt protected content before sending it.

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/api/contacts` | Get the user's contacts payload. |
| `PUT` | `/api/contacts` | Replace the payload with a JSON string body. |
| `DELETE` | `/api/contacts` | Delete the user's contacts. |

Invalid or missing authentication is rejected. Access-role or ownership violations are denied. API errors use Problem Details; file uploads can also fail for size or quota limits.
