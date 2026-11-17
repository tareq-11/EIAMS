Local stack security
====================

The local Compose stack requires a PostgreSQL password and a Seq first-run
administrator password hash. Copy ``.env.example`` to ``.env``, set both values
to unique, strong secrets, then run ``docker compose up --build``. Compose fails
when either value is empty, but does not assess password strength.
The database and Seq UI/API ports bind to ``127.0.0.1`` by default. If you set
either bind-address variable to a non-loopback address, you intentionally expose
that service to the corresponding network; firewall it and use a private network.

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
