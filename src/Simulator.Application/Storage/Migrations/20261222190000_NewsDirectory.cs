using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Simulator.Application.Storage.Migrations;

// SQL-owned directory, permissions and versioned views. No change to the tracked EF entities.
[DbContext(typeof(ResearchDb))]
[Migration("20261222190000_NewsDirectory")]
public sealed class NewsDirectory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE news_publishers (
                id text PRIMARY KEY CHECK (id ~ '^[a-z0-9-]{1,60}$'),
                name text NOT NULL CHECK (btrim(name) <> ''),
                category text NOT NULL CHECK (category IN ('macro','crypto','project')),
                purpose text CHECK (purpose IN ('primary','discovery','context')),
                competence text NOT NULL DEFAULT '',
                reserve boolean NOT NULL DEFAULT false,
                selected boolean NOT NULL DEFAULT false,
                CHECK (reserve OR purpose IS NOT NULL)
            );
            INSERT INTO news_publishers(id,name,category,purpose,reserve,selected) VALUES
                ('127','Bybit','crypto','primary',false,true),
                ('126','OKX','crypto','primary',false,true),
                ('244','Ethereum Foundation','project','primary',false,true),
                ('120','ФРС','macro','primary',false,true),
                ('121','SEC','macro','primary',false,true),
                ('172','CFTC','macro','primary',false,true),
                ('259','Минфин США','macro','primary',false,true),
                ('227','ЕЦБ','macro','primary',false,true),
                ('bea','BEA','macro','primary',false,true),
                ('register','Federal Register','macro','primary',false,true),
                ('eurostat','Eurostat','macro','primary',false,true),
                ('80','Tether','crypto','primary',false,true),
                ('21','Coinbase','crypto','primary',false,true),
                ('195','Bitcoin Optech','crypto','discovery',false,true),
                ('55','OpenZeppelin','crypto','discovery',false,true),
                ('26','SlowMist','crypto','discovery',false,true),
                ('7','The Defiant','crypto','discovery',false,true),
                ('1','CoinDesk','crypto','discovery',false,true),
                ('6','Blockworks','crypto','discovery',false,true),
                ('100','Unchained','crypto','discovery',false,true),
                ('103','Wu Blockchain','crypto','discovery',false,true),
                ('47','Glassnode','crypto','context',false,true),
                ('94','Coin Metrics','crypto','context',false,true),
                ('88','CoinShares','crypto','context',false,true),
                ('92','Deribit Insights','crypto','context',false,true),
                ('3','Decrypt','crypto',NULL,true,true),
                ('117','Nikkei Asia','crypto',NULL,true,true),
                ('bls','BLS','macro','primary',false,true),
                ('alfred','ALFRED через FRED','macro','context',false,true);

            UPDATE news_publishers SET competence=CASE
                WHEN id='127' THEN 'venue:BYBIT:PERPETUAL CONTRACT'
                WHEN id='126' THEN 'venue:OKX:PERPETUAL CONTRACT'
                WHEN id='120' THEN 'release:/newsevents/pressreleases/'
                WHEN id='172' THEN 'release:/PressRoom/PressReleases/'
                WHEN id='121' THEN 'release:/newsroom/press-releases/'
                WHEN id='227' THEN 'release:/press/pr/date/'
                WHEN category='project' AND purpose='primary' THEN 'project:ethereum:eth'
                ELSE '' END;
            CREATE TABLE news_channels (
                id text PRIMARY KEY CHECK (id ~ '^[a-zA-Z0-9-]{1,96}$'),
                publisher text NOT NULL REFERENCES news_publishers,
                format text NOT NULL CHECK (format IN ('rss','atom','html','bybit','okx','bls1','bls2','fred','register','unknown')),
                url text NOT NULL,
                topic text NOT NULL,
                enabled boolean NOT NULL DEFAULT false,
                parameters jsonb NOT NULL DEFAULT '{}' CHECK (jsonb_typeof(parameters) = 'object'),
                revision uuid NOT NULL DEFAULT gen_random_uuid(),
                verification text NOT NULL DEFAULT 'pending' CHECK (verification IN ('pending','origin','trial','verified','failed')),
                checked_at timestamptz,
                automatic boolean NOT NULL DEFAULT false,
                proof text,
                limitations text NOT NULL DEFAULT 'Охват истории не установлен',
                CHECK (verification = 'pending' OR (checked_at IS NOT NULL AND length(btrim(proof)) > 0 AND proof IS NOT NULL)),
                CHECK (NOT automatic OR verification = 'verified'),
                UNIQUE(publisher,url,topic)
            );
            WITH seed(id,publisher,format,url,topic,enabled,legacy) AS (VALUES
                ('Bybit','127','bybit','https://api.bybit.com/v5/announcements/index?locale=en-US','announcements',true,true),
                ('OKX','126','okx','https://www.okx.com/api/v5/support/announcements','announcements',true,true),
                ('source-244','244','rss','https://blog.ethereum.org/en/feed.xml','Ethereum Foundation',true,true),
                ('FedAll','120','rss','https://www.federalreserve.gov/feeds/press_all.xml','ФРС',true,false),
                ('source-121','121','rss','https://www.sec.gov/news/pressreleases.rss','SEC',true,false),
                ('source-172','172','rss','https://www.cftc.gov/rss.xml','CFTC',true,false),
                ('source-259','259','html','https://home.treasury.gov/news/press-releases','Минфин США',true,false),
                ('source-227','227','rss','https://www.ecb.europa.eu/rss/press.html','ЕЦБ',true,false),
                ('source-bea','bea','rss','https://apps.bea.gov/rss/rss.xml','PCE',true,false),
                ('source-register','register','register','https://www.federalregister.gov/api/v1/documents.json','SEC',true,false),
                ('source-eurostat','eurostat','html','https://ec.europa.eu/eurostat/web/products-euro-indicators/w/2-18062024-ap','HICP',true,false),
                ('source-80','80','rss','https://tether.io/feed/','Tether',true,false),
                ('source-21','21','html','https://www.coinbase.com/en-gb/blog','Coinbase',true,false),
                ('source-195','195','atom','https://bitcoinops.org/feed.xml','Bitcoin Optech',true,false),
                ('source-55','55','rss','https://www.openzeppelin.com/news/rss.xml','OpenZeppelin',true,false),
                ('source-26','26','rss','https://slowmist.medium.com/feed','SlowMist',true,false),
                ('source-7','7','rss','https://thedefiant.io/api/feed','The Defiant',true,false),
                ('source-1','1','html','https://www.coindesk.com/','CoinDesk',true,false),
                ('source-6','6','html','https://blockworks.com/news/archive','Blockworks',true,false),
                ('source-100','100','rss','https://unchainedcrypto.com/feed/','Unchained',true,false),
                ('source-103','103','rss','https://wublock.substack.com/feed','Wu Blockchain',true,false),
                ('source-47','47','rss','https://research.glassnode.com/rss/','Glassnode',true,false),
                ('source-94','94','rss','https://coinmetrics.substack.com/feed','Coin Metrics',true,false),
                ('source-88','88','html','https://coinshares.com/insights/research-data/','CoinShares',true,false),
                ('source-92','92','rss','https://insights.deribit.com/feed.xml','Deribit Insights',true,false),
                ('source-3','3','rss','https://decrypt.co/feed','Decrypt',false,false),
                ('source-117','117','rss','https://asia.nikkei.com/rss/feed/nar','Nikkei Asia',false,false),
                ('CPI','bls','rss','https://www.bls.gov/feed/cpi.rss','CPI',true,true),
                ('PAYEMS','alfred','fred','https://api.stlouisfed.org/fred/series/observations','PAYEMS',true,false),
                ('Jobs','bls','rss','https://www.bls.gov/feed/empsit.rss','employment',true,true),
                ('Fed','120','rss','https://www.federalreserve.gov/feeds/press_monetary.xml','FOMC',true,true),
                ('bls1-CPI','bls','bls1','https://api.bls.gov/publicAPI/v1/timeseries/data/CUUR0000SA0','CPI',true,true),
                ('bls1-employment','bls','bls1','https://api.bls.gov/publicAPI/v1/timeseries/data/CES0000000001','employment',true,true),
                ('bls2-CPI','bls','bls2','https://api.bls.gov/publicAPI/v2/timeseries/data/CUUR0000SA0','CPI',true,false),
                ('bls2-employment','bls','bls2','https://api.bls.gov/publicAPI/v2/timeseries/data/CES0000000001','employment',true,false)
            )
            INSERT INTO news_channels(id,publisher,format,url,topic,enabled,verification,checked_at,automatic,proof,parameters)
            SELECT id,publisher,format,url,topic,enabled,
                CASE WHEN legacy THEN 'origin' ELSE 'pending' END,
                CASE WHEN legacy THEN now() END,false,
                CASE WHEN legacy THEN 'Перенос канала #228, версия 60dc700' END,
                CASE WHEN format IN ('bybit','okx','register') THEN jsonb_build_object('pageSize',20)
                     WHEN id='source-bea' THEN jsonb_build_object('articleHost','www.bea.gov')
                     WHEN format = 'fred' THEN jsonb_build_object('series','PAYEMS','originFor','PAYEMS','originSeries','CES0000000001','agency','BLS','unit','thousands of persons')
                     WHEN format IN ('bls1','bls2') THEN jsonb_build_object('unit',
                         CASE WHEN topic='CPI' THEN 'index 1982-84=100' ELSE 'thousands of persons' END)
                     ELSE '{}'::jsonb END FROM seed;

            -- Only reviewed endpoints with an observed response and independent publisher check.
            -- No backdating of availability. Coverage comes from this installation's observations.
            WITH checked(id,at_utc) AS (VALUES
                ('Fed', '2026-12-22T18:46:58Z'::timestamptz),
                ('FedAll', '2026-12-22T18:40:58Z'::timestamptz),
                ('source-244', '2026-12-22T18:40:36Z'::timestamptz),
                ('source-172', '2026-12-22T18:41:22Z'::timestamptz),
                ('source-227', '2026-12-22T18:45:59Z'::timestamptz),
                ('source-bea', '2026-12-22T18:49:40Z'::timestamptz),
                ('source-80', '2026-12-22T18:46:31Z'::timestamptz),
                ('source-55', '2026-12-22T18:43:43Z'::timestamptz),
                ('source-100', '2026-12-22T18:44:39Z'::timestamptz),
                ('source-103', '2026-12-22T18:44:54Z'::timestamptz),
                ('source-47', '2026-12-22T18:45:10Z'::timestamptz),
                ('source-94', '2026-12-22T18:45:25Z'::timestamptz),
                ('source-92', '2026-12-22T18:47:29Z'::timestamptz),
                ('OKX', '2026-12-22T18:45:41Z'::timestamptz),
                ('bls1-CPI', '2026-12-22T18:47:12Z'::timestamptz),
                ('bls1-employment', '2026-12-22T18:47:27Z'::timestamptz),
                ('source-register', '2026-12-22T18:49:55Z'::timestamptz)
            )
            UPDATE news_channels c SET automatic=true, verification='verified', checked_at=s.at_utc,
                proof='AC04 · проверка издателя и получение через Web API · '||c.id,
                limitations=CASE
                    WHEN c.format='bls1' THEN 'Справочный ряд. Нет точного времени первого выпуска и пересмотра'
                    WHEN c.format='register' THEN 'Реестр SEC. Дата документа не подтверждает время доступности'
                    WHEN c.format='okx' THEN 'Индекс объявлений. Возможны поздние редакции и пропуски страниц'
                    ELSE 'С начала наблюдения. Глубина ленты ограничена, прежние редакции не доказаны' END
            FROM checked s WHERE c.id=s.id;

            WITH attempts(id,result,at_utc,reason) AS (VALUES
                ('Bybit', 'origin', '2026-12-22T18:53:26Z'::timestamptz, 'Индекс получен частично, оригиналы не подтверждены. Обрыв при повторе'),
                ('source-121', 'origin', '2026-12-22T18:41:10Z'::timestamptz, 'Лента получена, оригинал SEC вернул HTTP 403'),
                ('source-259', 'origin', '2026-12-22T18:41:37Z'::timestamptz, 'Снимок списка без отдельных редакций'),
                ('source-eurostat', 'failed', '2026-12-22T18:56:35Z'::timestamptz, 'Истёк срок запроса к источнику'),
                ('source-21', 'failed', '2026-12-22T18:43:07Z'::timestamptz, 'HTTP 403'),
                ('source-195', 'failed', '2026-12-22T18:57:43Z'::timestamptz, 'Истёк срок запроса к источнику'),
                ('source-26', 'origin', '2026-12-22T18:47:13Z'::timestamptz, 'Лента получена, оригинал вернул HTTP 403'),
                ('source-7', 'origin', '2026-12-22T18:44:06Z'::timestamptz, 'Лента получена, оригинал вернул HTTP 403'),
                ('source-1', 'failed', '2026-12-22T18:44:18Z'::timestamptz, 'HTTP 429'),
                ('source-6', 'failed', '2026-12-22T18:44:28Z'::timestamptz, 'HTTP 403'),
                ('source-88', 'origin', '2026-12-22T18:45:55Z'::timestamptz, 'Снимок списка без отдельных редакций'),
                ('source-3', 'origin', '2026-12-22T18:41:51Z'::timestamptz, 'Резерв. Есть лента, глубина истории не доказана'),
                ('source-117', 'origin', '2026-12-22T18:47:43Z'::timestamptz, 'Резерв. Метки времени не подтверждены'),
                ('CPI', 'failed', '2026-12-22T18:46:29Z'::timestamptz, 'HTTP 403'),
                ('PAYEMS', 'origin', '2026-12-22T18:46:36Z'::timestamptz, 'Для этого канала требуется ключ'),
                ('Jobs', 'failed', '2026-12-22T18:46:46Z'::timestamptz, 'HTTP 403'),
                ('bls2-CPI', 'origin', '2026-12-22T18:47:35Z'::timestamptz, 'Для этого канала требуется ключ'),
                ('bls2-employment', 'origin', '2026-12-22T18:47:42Z'::timestamptz, 'Для этого канала требуется ключ')
            )
            UPDATE news_channels c SET verification=a.result, checked_at=a.at_utc,
                proof='AC04 · проба без допуска · '||c.id, limitations=a.reason
            FROM attempts a WHERE c.id=a.id AND NOT c.automatic;

            ALTER TABLE project_sources ADD COLUMN channel_id text REFERENCES news_channels;
            -- The match must include the publisher identity, format and verified project.
            UPDATE project_sources SET channel_id='source-244'
                WHERE asset='ethereum:eth' AND host='blog.ethereum.org' AND format='rss'
                  AND url='https://blog.ethereum.org/en/feed.xml' AND status='verified'
                  AND proof='https://ethereum.org/what-is-ether/';
            WITH extra AS (
                SELECT DISTINCT asset,host FROM project_sources WHERE channel_id IS NULL
            )
            INSERT INTO news_publishers(id,name,category,purpose)
            SELECT 'old-'||md5(jsonb_build_array(asset,host)::text),coalesce(nullif(btrim(host),''),'unknown'),'project','primary'
            FROM extra;
            INSERT INTO news_channels(id,publisher,format,url,topic,enabled,verification,checked_at,automatic,proof)
            SELECT 'old-'||md5(jsonb_build_array(asset,host,url)::text),
                'old-'||md5(jsonb_build_array(asset,host)::text),
                CASE WHEN count(DISTINCT format)=1 AND min(format) IN ('rss','atom','html')
                     THEN min(format) ELSE 'unknown' END,
                url,asset,false,'pending',NULL,false,NULL
            FROM project_sources WHERE channel_id IS NULL GROUP BY asset,host,url;
            UPDATE project_sources SET channel_id='old-'||md5(jsonb_build_array(asset,host,url)::text)
                WHERE channel_id IS NULL;
            DO $check$
            BEGIN
                IF (SELECT count(*) FROM news_publishers WHERE selected) <> 29 OR EXISTS (
                    SELECT FROM project_sources p LEFT JOIN news_channels c ON c.id=p.channel_id
                    WHERE c.id IS NULL OR c.url <> p.url
                ) THEN RAISE EXCEPTION 'News catalog reconciliation failed'; END IF;
            END $check$;

            CREATE TABLE news_directory (
                singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
                storage_id uuid NOT NULL DEFAULT gen_random_uuid(),
                generation bigint NOT NULL DEFAULT 1
            );
            INSERT INTO news_directory DEFAULT VALUES;
            CREATE FUNCTION news_directory_changed() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                PERFORM pg_advisory_xact_lock(231,1);
                UPDATE news_directory SET generation=generation+1;
                RETURN NULL;
            END $body$;
            CREATE TRIGGER news_publisher_edit AFTER INSERT OR UPDATE OR DELETE ON news_publishers
                FOR EACH STATEMENT EXECUTE FUNCTION news_directory_changed();
            CREATE TRIGGER news_channel_edit AFTER INSERT OR UPDATE OR DELETE ON news_channels
                FOR EACH STATEMENT EXECUTE FUNCTION news_directory_changed();
            CREATE TRIGGER news_project_edit AFTER INSERT OR DELETE OR UPDATE OF symbol,asset,url,host,format,proof,status,channel_id ON project_sources
                FOR EACH STATEMENT EXECUTE FUNCTION news_directory_changed();

            CREATE FUNCTION news_channel_revision() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                IF NEW.id <> OLD.id THEN RAISE EXCEPTION 'Stable channel id required'; END IF;
                IF (NEW.publisher,NEW.format,NEW.url,NEW.topic,NEW.parameters) IS DISTINCT FROM
                   (OLD.publisher,OLD.format,OLD.url,OLD.topic,OLD.parameters) THEN
                    NEW.verification='pending';
                    NEW.checked_at=NULL;
                    NEW.automatic=false;
                    NEW.proof=NULL;
                    NEW.limitations='Требуется повторная проверка';
                END IF;
                NEW.revision=gen_random_uuid();
                RETURN NEW;
            END $body$;
            CREATE TRIGGER news_channel_revision BEFORE UPDATE ON news_channels
                FOR EACH ROW EXECUTE FUNCTION news_channel_revision();

            CREATE FUNCTION news_publisher_revision() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN
                UPDATE news_channels SET verification='pending',checked_at=NULL,proof=NULL,automatic=false
                    WHERE publisher=NEW.id;
                RETURN NEW;
            END $body$;
            CREATE TRIGGER news_publisher_revision AFTER UPDATE OF name,category,purpose,competence ON news_publishers
                FOR EACH ROW EXECUTE FUNCTION news_publisher_revision();
            GRANT SELECT ON news_directory,news_publishers,news_channels TO research_app;

            CREATE UNIQUE INDEX news_channel_identity ON news_channels(revision);
            CREATE TABLE news_requests (
                run_id uuid PRIMARY KEY REFERENCES research_runs(id) ON DELETE CASCADE,
                snapshot text NOT NULL
            );
            GRANT SELECT, INSERT ON news_requests TO research_app;
            CREATE TABLE news_epochs (
                revision uuid PRIMARY KEY,
                generation bigint NOT NULL
            );
            CREATE TABLE news_evidence (
                revision uuid NOT NULL, publication_id text NOT NULL REFERENCES publication_versions,
                observed bigint NOT NULL, available bigint NOT NULL, phase_at bigint NOT NULL,
                PRIMARY KEY(revision,publication_id,observed,phase_at)
            );
            CREATE INDEX news_evidence_phase ON news_evidence(revision,phase_at,available);
            CREATE INDEX news_evidence_available ON news_evidence(revision,available);
            CREATE TABLE news_facts (
                revision uuid NOT NULL, id text NOT NULL, publication_id text NOT NULL REFERENCES publication_versions,
                phase_at bigint NOT NULL, available bigint NOT NULL, author text NOT NULL, action text NOT NULL,
                scope text NOT NULL, phase text NOT NULL, supersedes text, withdrawn boolean NOT NULL DEFAULT false,
                PRIMARY KEY(revision,id,available)
            );
            CREATE INDEX news_facts_phase ON news_facts(revision,phase_at,available);
            CREATE INDEX news_facts_evidence ON news_facts(publication_id);
            CREATE TABLE news_intervals (
                revision uuid NOT NULL, from_ms bigint NOT NULL, to_ms bigint NOT NULL,
                observed bigint NOT NULL, expires bigint NOT NULL, complete boolean NOT NULL, reason text NOT NULL,
                pages integer NOT NULL CHECK (pages >= 0), items integer NOT NULL CHECK (items >= 0),
                CHECK (from_ms < to_ms), PRIMARY KEY(revision,from_ms,to_ms,observed)
            );
            CREATE INDEX news_intervals_end ON news_intervals(revision,to_ms,expires);
            CREATE FUNCTION news_recorded() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
                SET search_path=pg_catalog,public AS $body$
            BEGIN
                PERFORM pg_advisory_xact_lock(232,hashtext(NEW.revision::text));
                INSERT INTO public.news_epochs(revision,generation) VALUES(NEW.revision,1)
                ON CONFLICT(revision) DO UPDATE SET generation=news_epochs.generation+1;
                RETURN NEW;
            END $body$;
            REVOKE ALL ON FUNCTION news_recorded() FROM PUBLIC;
            CREATE TRIGGER evidence_added AFTER INSERT ON news_evidence FOR EACH ROW EXECUTE FUNCTION news_recorded();
            CREATE TRIGGER fact_added AFTER INSERT ON news_facts FOR EACH ROW EXECUTE FUNCTION news_recorded();
            CREATE TRIGGER interval_added AFTER INSERT ON news_intervals FOR EACH ROW EXECUTE FUNCTION news_recorded();
            GRANT SELECT ON news_epochs TO research_app;
            GRANT SELECT, INSERT ON news_evidence,news_facts,news_intervals TO research_app;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Восстановите согласованную резервную копию с архивом.");
}
