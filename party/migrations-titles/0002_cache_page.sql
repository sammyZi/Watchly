-- For the cache's page (/stats/cache): what each answer is, before the body, so that listing them reads no bodies.
-- The first day's copies go: they come back as they are asked for.
DROP TABLE titles;
CREATE TABLE titles (
  path TEXT PRIMARY KEY,   -- v3-cinemeta.strem.io/meta/movie/tt1160419.json
  kind TEXT NOT NULL,      -- one of KINDS in cache.js
  name TEXT,               -- the film's, series' or person's, when the answer has one
  size INTEGER NOT NULL,   -- of body, in bytes
  at INTEGER NOT NULL,     -- fetched, in ms
  seen INTEGER NOT NULL,   -- last asked for, in ms, to the day: cleaned up by it
  body TEXT NOT NULL
) WITHOUT ROWID;
CREATE INDEX titles_seen ON titles (seen, size);

-- Totals of a day. Nothing says who asked, or for what.
CREATE TABLE traffic (
  day TEXT PRIMARY KEY,
  looks INTEGER NOT NULL,     -- details asked for
  hits INTEGER NOT NULL,      -- of those, kept here already
  pictures INTEGER NOT NULL,  -- passed on to phones that couldn't get them
  got INTEGER NOT NULL,       -- bytes from the services
  sent INTEGER NOT NULL       -- bytes to the apps, before they are packed
) WITHOUT ROWID;

-- What went wrong, and the daily clean-ups; kept for 30 days.
CREATE TABLE log (
  day TEXT NOT NULL,
  what TEXT NOT NULL,
  times INTEGER NOT NULL,
  PRIMARY KEY (day, what)
) WITHOUT ROWID;
