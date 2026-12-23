CREATE TABLE IF NOT EXISTS wallets (
  user_id UUID PRIMARY KEY,
  balance_elx NUMERIC(18,4) NOT NULL,
  updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS holdings (
  user_id UUID NOT NULL,
  symbol VARCHAR(10) NOT NULL,
  grams NUMERIC(18,4) NOT NULL,
  avg_cost_elx NUMERIC(18,4) NOT NULL,
  compound_slug VARCHAR(64) NOT NULL DEFAULT 'elemental',
  product_label VARCHAR(160),
  PRIMARY KEY (user_id, symbol, compound_slug)
);

CREATE TABLE IF NOT EXISTS ledger (
  id UUID PRIMARY KEY,
  user_id UUID NOT NULL,
  kind VARCHAR(16) NOT NULL,
  elx NUMERIC(18,4) NOT NULL,
  symbol VARCHAR(10),
  grams NUMERIC(18,4),
  order_id UUID,
  compound_slug VARCHAR(64) NOT NULL DEFAULT 'elemental',
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- One row per order whose grams were put into the holdings. The dedupe mark in processed_messages only knows
-- the message; this knows the order, so a repeat under a new message id cannot deliver twice and a delivered
-- order cannot be refunded as well.
CREATE TABLE IF NOT EXISTS asset_credits (
  order_id UUID PRIMARY KEY,
  user_id UUID NOT NULL,
  credited_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS asset_credits_user ON asset_credits (user_id);

-- Orders closed by a refund request whose customer has no wallet, which is what a deleted account leaves behind: a
-- late charge must still be refused. The order id and the time, never the customer, and for 30 days (see below).
CREATE TABLE IF NOT EXISTS closed_orders (
  order_id UUID PRIMARY KEY,
  closed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS processed_messages (
  message_id UUID PRIMARY KEY,
  event_type VARCHAR(64) NOT NULL,
  order_id UUID,
  processed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX IF NOT EXISTS ledger_buy_order
  ON ledger (order_id) WHERE kind = 'buy' AND order_id IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ledger_refund_order
  ON ledger (order_id) WHERE kind = 'refund' AND order_id IS NOT NULL;
-- A user's lines in time order: GET /api/v1/me/ledger pages on it (read backwards for newest first) and the
-- account erasure deletes by it. The id breaks ties between lines written in the same microsecond.
CREATE INDEX IF NOT EXISTS ledger_user_time ON ledger (user_id, created_at, id);

-- Transactional outbox: events are inserted in the same transaction as the ledger change that caused them;
-- OutboxRelay publishes them afterwards and stamps published_at.
CREATE TABLE IF NOT EXISTS outbox (
  id UUID PRIMARY KEY,
  event_type VARCHAR(64) NOT NULL,
  payload JSONB NOT NULL,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  published_at TIMESTAMPTZ
);
CREATE INDEX IF NOT EXISTS outbox_pending ON outbox (created_at) WHERE published_at IS NULL;

-- Invariants the database enforces even if application code is wrong. Re-created each boot to stay
-- idempotent, each in ONE statement: with DROP and ADD apart, another instance could write a forbidden row in
-- between. NOT VALID checks every new write but skips scanning old rows, so a legacy row can never turn startup
-- into a restart loop.
ALTER TABLE wallets
  DROP CONSTRAINT IF EXISTS wallets_balance_non_negative,
  ADD CONSTRAINT wallets_balance_non_negative CHECK (balance_elx >= 0) NOT VALID;
ALTER TABLE holdings
  DROP CONSTRAINT IF EXISTS holdings_amounts_non_negative,
  ADD CONSTRAINT holdings_amounts_non_negative CHECK (grams >= 0 AND avg_cost_elx >= 0) NOT VALID;
ALTER TABLE ledger
  DROP CONSTRAINT IF EXISTS ledger_entry_valid,
  ADD CONSTRAINT ledger_entry_valid
    CHECK (elx >= 0 AND kind IN ('grant', 'buy', 'refund', 'sell')) NOT VALID,
  -- The rules of the LedgerEntry record: purchases and refunds name their order and nothing else does, a trade
  -- moves KREDI (a zero refund is the tombstone of an uncharged order), a sale says what was sold.
  DROP CONSTRAINT IF EXISTS ledger_entry_shape,
  ADD CONSTRAINT ledger_entry_shape
    CHECK ((kind IN ('buy', 'refund')) = (order_id IS NOT NULL)
       AND (kind NOT IN ('buy', 'sell') OR elx > 0)
       AND (kind <> 'sell' OR (symbol IS NOT NULL AND grams IS NOT NULL AND grams > 0))) NOT VALID;

-- Every row about a user belongs to a wallet. Added only when missing, because adding a foreign key locks both
-- tables. (DO bodies are quoted with ' and not $$: Spring splits this file on ; outside single quotes.)
-- A release that is still running takes the wallets table first and the others after it. This block does the same,
-- and in the one mode that waits for all of its transactions, or the two would deadlock. When it cannot get the
-- table in 5 s it gives up, so a stuck transaction fails this start instead of stopping every wallet behind it.
-- Then it looks again: another instance may have added the keys in the meantime.
-- The delivery marks go with their wallet, because the release before them does not know it has to delete them.
DO '
DECLARE child TEXT;
BEGIN
  IF (SELECT count(*) FROM pg_constraint
      WHERE conname IN (''holdings_wallet'', ''ledger_wallet'', ''asset_credits_wallet'')) = 3 THEN
    RETURN;
  END IF;
  SET LOCAL lock_timeout = ''5s'';
  LOCK TABLE wallets IN ACCESS EXCLUSIVE MODE;
  FOREACH child IN ARRAY ARRAY[''holdings'', ''ledger'', ''asset_credits''] LOOP
    IF NOT EXISTS (SELECT 1 FROM pg_constraint
                   WHERE conname = child || ''_wallet'' AND conrelid = child::regclass) THEN
      EXECUTE format(
        ''ALTER TABLE %I ADD CONSTRAINT %I FOREIGN KEY (user_id) REFERENCES wallets (user_id) %s NOT VALID'',
        child, child || ''_wallet'', CASE child WHEN ''asset_credits'' THEN ''ON DELETE CASCADE'' ELSE '''' END);
    END IF;
  END LOOP;
END';

-- One welcome grant per wallet. An index cannot be NOT VALID; a database that already holds two grants for a
-- user keeps running without it, and PostgreSQL (not the wallet) writes a warning to its log at every start.
DO '
BEGIN
  CREATE UNIQUE INDEX IF NOT EXISTS ledger_grant_user ON ledger (user_id) WHERE kind = ''grant'';
EXCEPTION WHEN unique_violation THEN
  RAISE WARNING ''ledger_grant_user was not created: a user has more than one welcome grant'';
END';

-- Deliveries from before asset_credits existed. A processed AssetsCreditedEvent means its grams are in the
-- holdings, so an old delivery that is sent again under a new message id stays without effect. Before the
-- retention below, which removes those marks; the join leaves out accounts that were erased since.
INSERT INTO asset_credits (order_id, user_id)
SELECT bought.order_id, bought.user_id
FROM ledger bought
JOIN processed_messages delivered
  ON delivered.order_id = bought.order_id AND delivered.event_type = 'AssetsCreditedEvent'
JOIN wallets USING (user_id)
WHERE bought.kind = 'buy'
  -- Without this line every start would check a month of orders against the wallets again.
  AND NOT EXISTS (SELECT 1 FROM asset_credits done WHERE done.order_id = bought.order_id)
ON CONFLICT DO NOTHING;

-- Retention: published events and dedupe marks only matter while a redelivery is possible. Runs each boot.
DELETE FROM outbox WHERE published_at < NOW() - INTERVAL '7 days';
-- ponytail: per-boot only (every deploy restarts); add a @Scheduled job if uptime gets long.
DELETE FROM processed_messages WHERE processed_at < NOW() - INTERVAL '30 days';
DELETE FROM closed_orders WHERE closed_at < NOW() - INTERVAL '30 days';
