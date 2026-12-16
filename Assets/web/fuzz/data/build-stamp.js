/* data/build-stamp.js - which tree this build was cut from (owner 2026-12-01, T&C 1.0, the website's stale-tab check in
 * ui/stale-check.js). Empty in the repository: the web deploy may overwrite this line with the tree's sha in its staged
 * copy, and writes the same sha into version.json beside index.html ({ "v": "1.0", "tree": "<sha>" }). While it stays
 * empty the check compares the version only. */
export const BUILD_TREE = '';
