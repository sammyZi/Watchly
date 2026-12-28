-- Titles' details as the services gave them. Nothing says who asked: only what for, and the day it last was.
CREATE TABLE titles (
  path TEXT PRIMARY KEY,   -- v3-cinemeta.strem.io/meta/movie/tt1160419.json
  body TEXT NOT NULL,
  size INTEGER NOT NULL,   -- of body, in bytes
  at INTEGER NOT NULL,     -- fetched, in ms
  seen INTEGER NOT NULL    -- last asked for, in ms, to the day: cleaned up by it
) WITHOUT ROWID;
CREATE INDEX titles_seen ON titles (seen, size);
