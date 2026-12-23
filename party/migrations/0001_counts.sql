-- Totals only: no row stands for a device or a person.
CREATE TABLE counts (
  day TEXT NOT NULL,       -- 2026-12-24, UTC
  app TEXT NOT NULL,       -- phone, tv, lg, samsung, windows, linux
  version TEXT NOT NULL,
  country TEXT NOT NULL,   -- two letters, XX when unknown
  devices INTEGER NOT NULL,
  month INTEGER NOT NULL,  -- of those, the ones on their first day this month: summed, a month's devices
  new INTEGER NOT NULL,    -- of those, the ones never counted before
  PRIMARY KEY (day, app, version, country)
) WITHOUT ROWID;
