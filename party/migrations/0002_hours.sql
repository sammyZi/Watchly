-- The same totals by the hour, for the stats page's hourly graph. Counted from the day this was added.
CREATE TABLE hours (
  day TEXT NOT NULL,       -- 2026-12-29, UTC
  hour INTEGER NOT NULL,   -- 0 to 23, UTC: when the devices were counted, which is the first time they opened the app that day
  app TEXT NOT NULL,
  version TEXT NOT NULL,
  country TEXT NOT NULL,
  devices INTEGER NOT NULL,
  new INTEGER NOT NULL,
  PRIMARY KEY (day, hour, app, version, country)
) WITHOUT ROWID;
