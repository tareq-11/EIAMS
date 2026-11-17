Local stack security
====================

The local Compose stack requires a PostgreSQL password and a Seq first-run
administrator password hash. Copy ``.env.example`` to ``.env``, set both values
to unique, strong secrets, then run ``docker compose up --build``. Compose fails
when either value is empty, but does not assess password strength.
The database and Seq UI/API ports bind to ``127.0.0.1`` by default. The API
ports (``5000`` for HTTP and ``5001`` for HTTPS) bind to ``127.0.0.1`` as well,
through the ``API_BIND_ADDRESS`` variable. If you set any bind-address
variable to a non-loopback address, you intentionally expose that service to
the corresponding network; firewall it and use a private network. The local API
speaks plain HTTP, so a deployment that exposes it terminates TLS in front of
it and keeps the container bound to loopback wherever possible.

Generate a Seq-compatible salted hash without putting the plaintext password in
shell history (the command prompts for it)::

  docker run --rm -it datalust/seq:2026.1.17526 config hash

Paste the result into ``SEQ_ADMIN_PASSWORD_HASH`` in ``.env`` as a single-quoted
value, for example ``SEQ_ADMIN_PASSWORD_HASH='<generated-hash>'``. Seq hashes
commonly contain ``$``; single quotes ensure Compose treats them literally.
Compose passes the value as ``SEQ_FIRSTRUN_ADMINPASSWORDHASH``. Do not put the
plaintext password in the Compose file or source control. These first-run
settings apply only to a newly initialized Seq data directory. Existing Seq
installations are not retroactively secured: verify their authentication and
admin credentials through Seq's supported configuration/UI before exposing them.

The Compose database bind uses the existing ``./.containers/db`` data directory.
Changing ``POSTGRES_PASSWORD`` here only sets the container's initialization
environment; it does **not** rotate credentials in an already initialized
PostgreSQL data directory. Do not delete that directory to apply a new password.
For an existing database, use a planned, backed-up database credential rotation
and update application credentials as a separate maintenance operation.

``Include Error Detail`` is disabled for this Compose connection. API log
ingestion into Seq remains available over the Compose network; if authentication
is enabled on the ingestion endpoint in a deployment, configure the matching
Seq API key through the application's secret/configuration mechanism rather than
committing a key here.

The ``web-api`` service needs two more required values in ``.env`` besides the
PostgreSQL password and the Seq hash: ``JWT_SECRET`` (the HMAC-SHA256 signing
key, at least 32 bytes) and ``BOOTSTRAP_ADMIN_PASSWORD``. The API refuses to
start when the JWT secret is missing or shorter than 32 bytes, and the
bootstrap administrator is rejected unless its password satisfies the
application's strong-password rule: 8 to 128 characters with at least one
upper-case letter, one lower-case letter, one digit and one non-alphanumeric
symbol. Generate the signing key with ``openssl rand -base64 48``. The
bootstrap administrator identity (``BOOTSTRAP_ADMIN_EMAIL``,
``BOOTSTRAP_ADMIN_USERNAME``, ``BOOTSTRAP_ADMIN_FIRST_NAME`` and
``BOOTSTRAP_ADMIN_LAST_NAME``) is optional and defaults to
``admin@example.invalid`` / ``admin`` / ``Local`` / ``Administrator``.

The Compose file supplies the remaining API configuration so the container can
start on a fresh machine:

* ``ASPNETCORE_ENVIRONMENT`` defaults to ``Development``. The refresh cookie
  is issued with the ``Secure`` attribute in Production, so a Production
  default over this plain-HTTP local stack would make browsers drop the
  refresh cookie. A real deployment must set ``ASPNETCORE_ENVIRONMENT=Production``,
  terminate TLS and set an explicit ``AllowedHosts``. Note that the local
  ``docker-compose.override.yml`` used by the Visual Studio workflow pins
  ``ASPNETCORE_ENVIRONMENT=Development`` for the ``web-api`` service, so a
  deployment that renders only ``docker-compose.yml`` is the path that honours
  the environment override.
* ``AllowedHosts`` defaults to ``localhost``. The wildcard ``*`` from
  ``appsettings.json`` is rejected outside Development and Testing, so the
  explicit host keeps the API startable when the environment is overridden.
* ``Jwt__Issuer``, ``Jwt__Audience`` and ``Jwt__ExpirationInMinutes`` default
  to ``CleanArchitecture.Api``, ``CleanArchitecture.Client`` and ``60``.
* ``Jwt__RequireHttpsMetadata`` defaults to ``false`` because the local stack
  speaks plain HTTP. ``appsettings.Development.json`` sets the same value and
  is published into the image, but no ``appsettings.Production.json`` exists,
  so the explicit value is what keeps a Production override usable.
* ``DatabaseMigrations__ApplyOnStartup`` defaults to ``true`` so a fresh
  database receives its schema. The application applies migrations only in the
  Development environment; deployed environments run one dedicated
  migration-owner job instead.
* ``Cors__AllowedOrigins`` and
  ``Authentication__RefreshTokenTransport__AllowedCookieOrigins`` stay unset.
  The API refuses to start when either one is non-empty, because browser
  requests must reach the API through the UI's same-origin ``/api/v1`` proxy.
* The published API ports bind to ``127.0.0.1`` through ``API_BIND_ADDRESS``.
  Override it only for a deliberately exposed environment, and terminate TLS
  in front of the API there: the container itself serves plain HTTP.

Every one of those values except the two required secrets can be overridden
through ``.env``; see ``.env.example`` for the full list of names.

The repository pins .NET SDK 10.0.403 and the API image to ASP.NET runtime
10.0.14. The .NET 10.0.14 security release lists SDK 10.0.403 as a matching SDK.
To install it for only your user (without changing system-wide SDKs), follow the
official `.NET install instructions <https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script>`_
and use ``dotnet-install.sh --version 10.0.403 --install-dir "$HOME/.dotnet"``.
Install that SDK locally to build from this checkout. Updating the repository
does not update the host's separately installed shared runtime; any service
already running on that host must be assessed and updated separately. Do not
remove or recreate existing services/volumes as part of this repository change.

Upstream references:

* `.NET 10.0.14 release notes <https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.14/10.0.14.md>`_
* `Seq Docker deployment documentation <https://datalust.co/docs/docker-deployment-overview>`_
* `Published Seq image tags <https://hub.docker.com/r/datalust/seq/tags>`_
