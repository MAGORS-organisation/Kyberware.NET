# Upgrade Tests

**Audience:** contributors.
**Purpose:** this file says what to change in the upgrade tests when you change Kyberware, and what to do when a run fails.

`upgrade.py` installs a published release and fills it with test data through its own API. Then it upgrades the
installation to this version, goes back, and upgrades it again. An installation from before `1.0.0-b1` has one database role
for all services. The test then gives each service a role of its own, and goes back one more time. Each of these changes is a
**move**. The steps and the commands of a move come from the procedures in the main [README.md](../../README.md#upgrade).

After each move, the test compares each stored value and each answer with the ones from before. It asks for the answers two
times. The first time, Valkey still has the entries of the other release, because a move does not start it again. Only when
the new Compose file changes the service `valkey`, these entries are gone, and the log says so. The second time, the caches
are empty, and the edge nodes read the old rows from PostgreSQL. The names of these checks end with `from the database`.
At the end, the release writes into each of its tables. It first changes and ends the entries that the release before made,
and then it makes its own.

These commands do the same as the workflow does for the newest release. The workflow also runs `compose` with `--from` for
each of the two releases before, and `compose` and `helm` with `--from <version of the source>`. The header of `upgrade.py`
says what you need for the commands. The first one also needs the .NET SDK:

```sh
python3 .github/scripts/cli-package.py package --rid linux-x64 --out artifacts/cli --smoke never
python3 tests/upgrade/upgrade.py compose --build --restore --cli artifacts/cli
python3 tests/upgrade/upgrade.py helm --build
python3 tests/upgrade/upgrade.py size --build
```

`--restore` also plays the procedure "Restore the Database", and `--cli` compares the CLI clients of both versions. Without
these options, the log says what the run left out. `--from` selects a different old release. If it is the version of the
source, for example `1.0.0-b1-dev`, the test makes only a first start of this version.
[CONTRIBUTING.md](../../CONTRIBUTING.md#database-migrations-and-upgrades) has the rules for a database migration.

## 1. Adapt the Tests to Your Change

Do this in the pull request that has your change.

| Your change | What the tests need |
| :--- | :--- |
| A column or a table has no use anymore. | The release before still reads it, so keep it for one release. A shadow property keeps a column in the model of EF Core, for example `builder.Property<string?>("Name").HasColumnName("name")`. Without it, the next migration removes the column. One release later, remove it and name it in `REMOVED`. |
| A table gets a new column, or a column does not permit `NULL` anymore. | The release before does not know this, and it must still store its rows. So the column permits `NULL` or has a default in the database. If it does not, the comparison says `each new row needs a value for …`. |
| A migration needs more rights, for example to create a database role. | In the Helm run, the role of the migration owns its database and has no other right, as with a managed service. The run fails when a migration needs more. With Docker Compose, the files in `deploy/postgres/init` do not run for a database that exists. |
| A service needs a new right in the database, for example for a new table. | Nothing. Add the right to the list of the migration ([docs/arch.md](../../docs/arch.md#5-deployment), "Database roles"). The integration tests check the rights. This test sees only the statements that it runs. When one of them has no right, the check `PostgreSQL reports no error` fails with `permission denied`, but only when each service has a role of its own: after the fourth move, and at the first start of this version. |
| A procedure to back up, restore, upgrade, go back, or change the database roles in `README.md` has a new step, has a step less, or a step starts with other words. | Change the list of the steps in `installation.py` (`back_up`, `restore`, `upgrade`, `go_back`, or `give_roles` of the classes `Compose` and `Helm`). Each entry has the first words of a step and its action. `test_upgrade.py` fails until both agree. It does not run the commands, so also run the test, for example when you change only a command. When you change "Restore the Database", run the test with `--restore` two times: from the last release, and with a first start. Only the backup of the first start has the rights of the database roles. |
| The same for "Option A" or "Option B" in `README.md`. | `install` plays the `README.md` of the release that it installs: the one of each of the last three releases, and the one of this version. So keep the list for the old releases, and accept the new form too, as `Helm.install` does for the step that creates the database roles. `test_upgrade.py` plays both options of this `README.md`. Only a run plays the ones of the old releases. |
| An operator must do something during the upgrade, for example add a variable to `deploy/.env`. | Write a step into the procedure "Upgrade" of `README.md`, and give it an action, for example `self.set_value(name, value)`. The tests do not read `CHANGELOG.md`, so a step that is only there is not tested. |
| An operator can change to something new after the upgrade, for example to three database roles. | Do not change the first three moves: they show that an installation works without it. Write the new procedure as a method of the classes `Compose` and `Helm`, as `give_roles`. In `upgrade()` of `upgrade.py`, add this method to the end of `moves`, and after it one more way back. |
| A new installation needs a new variable in `deploy/.env`. | Add it to `_values` of the class `Compose`. An old release gets only the variables that are in its own `deploy/.env.example`. Thus the upgrade also shows what happens to an operator who does not have the new variable. |
| An operator needs a new value of the chart. | Each Helm run starts with the chart of an old release, and an old chart refuses a value that it does not know. So do not add the value to `kind/my-values.yaml`. The action of the step that asks for it writes it (`_write_values()`). |
| A setting gets a new name. | The upgrade keeps the `.env`, the `docker-compose.override.yml`, and the `my-values.yaml` of the operator. To show what the old name does, add it to `OWN_SETTINGS` (`installation.py`). If the operator must write the new name, the action of the step in `README.md` does it. If a service or the chart refuses the old name, add it to `OLD_NAMES`: after the first upgrade, the test sets the old name, and the message must have the new one. When a setting of `deploy/docker-compose.yml` does not use its variable of `deploy/.env` anymore, the upgrade stops and names both. Then add them to `REMOVED_VARIABLES`. |
| There is a new rate limit. | All requests of the tests come from one address. Raise the limit in `OWN_SETTINGS`. |
| A route, a parameter, or a member of the API changes. | `data.py` calls the old release and this version. `seed()` fills each of them, and `_read()` compares their answers. `LISTS` has the lists: each entry from before a move must still be there. Use a call that both know. If there is none, call the new route first and then the old one, as `_old_clicks()` does. |
| A command of the CLI client changes, or a server refuses the client of an old release. | Run the test with `--cli`. `READS` in `clients.py` has the commands. The client of the other version must print the same values. Or it must end with an exit code other than 0 and with a text on standard error. The client of an old release prints the `detail` of an answer with `400`, so the server can say there what to do. The log of the test shows this text. Read it: only a person can say whether it is clear. |
| `deploy/Caddyfile` or a file in `deploy/postgres` changes. | An upgraded installation does not get the change. If it needs the change, write a step into the procedure "Upgrade". For a new path, also change the proxy in `kind/front.yaml`. |
| Kyberware stores something new. | The comparison of the stored values finds each table by itself. A check names a table that has no row before a move, or no new row after it. In `seed()`, make the new data, in `_read()`, ask for them, and in `_write_each_table()`, let each release write them. |
| A migration changes a table with many rows, or a table or a statement of the statistics. | Nothing. `size.py` and `size.sql` make the database of `1.0.0-a1`, the oldest release that an operator can upgrade: its schema, its statistics with the statements of its tag, and many rows. Your migration must work on exactly this database, so do not adapt the data to the new schema. Add rows only when your migration needs rows that are not there. |

A change is sometimes different from the rule on purpose. Each of these lists has one line for each exception, with its
reason. A reviewer then sees it.

| List | An entry says |
| :--- | :--- |
| `REMOVED` (`rows.py`) | A release removes this table or this column. The release before must not use it anymore. |
| `REMOVED_VARIABLES` (`installation.py`) | This setting of the Compose file does not use this variable of `deploy/.env` anymore, and `CHANGELOG.md` says what the operator must do. |
| `MOVING` (`rows.py`) | The services change this column themselves, also without an upgrade: always, or only until the row meets the condition. |
| `GOING` (`rows.py`) | The services also delete a row of this table themselves, but only until the row meets the condition. |
| `NO_NEW_ROW` (`rows.py`) | No request makes a row in this table, so the test does not expect one after a move. |
| `REWRITES` (`size.py`) | This migration writes a whole table again, and nobody waits for it. |
| `ONLY_WITH_THE_BACKUP` (`upgrade.py`) | This release cannot use the new database, and `CHANGELOG.md` says so. The way back is the backup. The newest release never belongs here: in Kubernetes, its pods serve while the migration runs. |
| `KNOWN_DEFECTS` (`data.py`) | This check does not run on an old release, because the release has a defect. The entry names the release that corrects it. |

When you change a check, show one time that it can fail. Two examples for a temporary change:

- Add a migration with `ALTER TABLE links ADD COLUMN defect integer; SELECT pg_sleep(8);`, and run
  `python3 tests/upgrade/upgrade.py size --build --links 50000 --clicks 300000`. The test must say that the migration holds a
  short link back for about 8 seconds.
- In the statement of `DapperLinkStore.cs`, replace `d.consent_mode_override` by `NULL::text`, and run
  `python3 tests/upgrade/upgrade.py compose --build`. The test must say that the consent mode of a domain does not count
  anymore, and only when the answer comes from the database.

## 2. When a Run Fails

1. Read the end of the log. It has all failures, with the expected value and the value that the test got. The summary of the
   job and the annotations of the pull request have them too.
2. Look at the artefact `upgrade-<job>` of the workflow, or at the folder `report` on your computer. It has the logs of the
   services, the expected answers (`before.json`), and the state of the containers or of the cluster.
3. Run the same test on your computer with `--keep`. The installation then continues to run at `https://localhost:18443`. The
   last lines of the log say how to remove it.
4. Make sure that the computer is not the reason. On a very busy computer, an edge node can need one minute to start. Then the
   check `a visitor waits` fails, or `docker compose up -d` of a release before `1.0.0-b1` ends with `is unhealthy`. From
   `1.0.0-b1`, a service has two minutes for its start. The log of the edge node has the time
   in the line with `compiled its expressions in`. The normal time is less than 10 seconds (10000 ms). If it is much longer,
   run the test again when the computer has less work.

If somebody stops the test, for example with `kill -9`, the installation stays. Remove it before the next run:

```sh
docker compose -p kyberware-upgrade-test down --volumes
kind delete cluster --name kyberware-upgrade-test
```

## 3. Files

| File | Contents |
| :--- | :--- |
| `upgrade.py` | The program: `compose`, `helm`, `size`, and `plan`. The order of the moves, and the report. |
| `readme.py` | Reads the procedures and the commands of `README.md`. |
| `installation.py` | An installation with Docker Compose (Option A) and with Helm (Option B): each step of an operator. |
| `data.py` | The test data, the expected answers, what one release starts and the next one ends, and the checks. |
| `rows.py` | The copy of each table, and the comparison of each stored value. |
| `hooks.py` | A receiver of webhooks that checks both signatures. It knows what each release signs. |
| `clients.py` | The CLI client of one version with the server of the other one. |
| `size.py`, `size.sql` | Each migration on a database of production size, and the time that a visitor waits. |
| `kind/` | The cluster, the proxy in the place of an Ingress controller, and the values file of the operator. |
| `test_upgrade.py` | Unit tests without Docker. They also run in the required check `Version files agree`. |
