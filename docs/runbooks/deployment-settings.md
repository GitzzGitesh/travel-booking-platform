# Deployment settings

**When:** before the first deployment of each environment, and when its address or proxy changes.
**Owner:** whoever deploys. There is no hosting yet (Q2), so these steps have not been tried on a real environment.

Secrets come from Key Vault, never from Git, this file or a ticket.

## Addresses

| Setting | Where | Value | Without it |
|---|---|---|---|
| `NG_ALLOWED_HOSTS` | customer-web server, environment variable | The site's host names, comma-separated, without `https://` | **Every page answers 400 Bad Request.** Only static files are served. This protects against forged host names, so never use `*` |
| `PUBLIC_ORIGIN` | customer-web, build time and run time, production only | `https://` and the host | Search engines are kept out (`customer-web-seo.md`) |
| `AllowedHosts` | Api | The Api's host names, separated by `;` | Only `localhost` is answered; everything else is 400 |
| `ForwardedHeaders:KnownProxies` or `KnownNetworks` | Api | The address or network of our own proxy only | All visitors look like one and share one rate limit |
| `Cors:AllowedOrigins` | Api | Empty while each site and its `/api` share one address | Calls from other addresses are refused, which is the safe default |

## The hosts do not start without

- The connection strings of their modules (`database-go-live.md`).
- Outside Development, `Orders:TripDocuments:Issuer` (Q30), for the Api and the Worker.

## Check after a deployment

1. Open `/` and `/hotels`: a page, not "Bad Request". If it is 400, the server's log says `URL with hostname "…" is not allowed`: correct `NG_ALLOWED_HOSTS` and restart.
2. Open `/robots.txt`: closed on every site but production.
3. Open the Api's `/health/ready`: `Healthy` means every module's database answers. On 503, the Api's log names the one that failed.

## Health probes

| Probe | Address | On failure |
|---|---|---|
| Liveness | `/health` | Restart the instance. It does not look at the database, so an outage there restarts nothing |
| Readiness | `/health/ready` | Send no traffic. The answer is kept for 5 seconds; give the probe a timeout of at least 5 seconds |

## Do NOT

- Set `PUBLIC_ORIGIN` on a test site.
- Set `ASPNETCORE_FORWARDEDHEADERS_ENABLED`: it trusts every sender.
- Turn on a `DevelopmentSignIn` setting: startup refuses it outside Development.
