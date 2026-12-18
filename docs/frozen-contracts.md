# Frozen contracts

The files below are contracts that other services, stored data or clients rely
on. Modifying, deleting or renaming a listed file needs a change request: an
issue titled "Change request: ..." that the owner has accepted, linked in the
pull request. Adding new files (for example a new migration or a new event) is
fine.

`scripts/gate.ps1` reads the list below. Keep one entry per line, in the form
``- `glob` : reason``. `**` matches any number of folders, `*` matches within one
folder.

## The list

Nothing is frozen yet. Add a line here when something must not change, for
example a database migration that already ran, a message other services read,
or a public API file.

## Examples

Copy a line into the list above and remove the word "Example".

Example - `src/**/Migrations/*.cs` : applied database migrations; databases already ran them

Example - `src/**/*.proto` : gRPC contracts shared with clients

Example - `api/openapi.yaml` : the public API description; clients are generated from it
