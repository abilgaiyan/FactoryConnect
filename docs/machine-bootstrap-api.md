# Machine bootstrap API

Requires an authenticated AdministratorWrite session. This is an initial commissioning interface, not a production deployment command.

POST /api/admin/v1/bootstrap/machines/preview with X-FC-Request: preview-machine-bootstrap and JSON body containing document (the complete version 1 machine bootstrap JSON as a string). Preview validates the document and returns sourceSha256, machineCount and machineIds. It does not query SQL or establish that existing masters are compatible.

POST /api/admin/v1/bootstrap/machines/import with X-FC-Request: import-machine-bootstrap and the same document string plus expectedSha256 from preview. A changed document is rejected. The digest binds content, not an approval token or a database snapshot.

Import returns completed and per-master receipts. A failure can leave earlier steps committed. Retry the identical reviewed document after resolving the conflict; never assume a failed response means no writes. No machine activation or acquisition cursor updates are performed.

Use an isolated restored database first. Organization and planning commissioning are separate prerequisites for runtime cutover. Do not send credentials in the document. Gajra source mapping and end-to-end qualification remain required.
