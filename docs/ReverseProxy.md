# Reverse Proxy

Zooid runs inside Jellyfin, so a proxy that serves Jellyfin well mostly serves Zooid too. Servers sign each call and each answer, though, so the proxy must pass Zooid's calls through unchanged. This page lists what that takes.

!!! info "Links never go through the proxy"
    A linked file's `.strm` points at Jellyfin's own loopback address, such as `http://127.0.0.1:8096/zooid/link/...`. Jellyfin reads it directly, and the link route refuses any request that came through a proxy. Nothing on this page applies to it.

## What the Proxy Must Keep

Each signed call covers its method, path, query, `Range` header, and body. Each answer covers its status and body. A proxy that changes any of these makes the other server refuse the call or the answer.

| Keep | Why |
| :--- | :--- |
| The path, with any base path | The signature covers the whole path the caller asked for, and Jellyfin checks it with its **Base URL** in front. A proxy that strips `/jellyfin` from `https://media.example.com/jellyfin/zooid/...` breaks every call. Pass the path as it came, and set Jellyfin's **Base URL** to `/jellyfin` |
| The query | Pairs may come in any order, but each must arrive as sent. Do not decode, re-encode, or drop query values |
| The `Range` header | File reads and streams sign the range they ask for |
| Request and answer bodies | Do not rewrite, inject into, or minify them. Compression is fine only when the caller asks for it, and Zooid never does |
| Every `X-Zooid-` header, both ways | Calls carry `X-Zooid-From`, `X-Zooid-To`, `X-Zooid-Nonce`, `X-Zooid-Time`, `X-Zooid-Sig`, `X-Zooid-Protocol`, and `X-Zooid-Min-Protocol`, and on some routes `X-Zooid-Version`. Answers carry `X-Zooid-From`, `X-Zooid-Time`, and `X-Zooid-Sig`, and a piece list also carries `X-Zooid-File-Id` and `X-Zooid-Permit` |
| The status | An answer is signed with its status. A proxy that turns a `412` or `429` into an error page of its own breaks the answer |

## Settings for Zooid's Calls

| Setting | Value | Why |
| :--- | :--- | :--- |
| HTTPS | On, for any public address | Zooid refuses plain `http://` to a public address. Plain HTTP works only inside a private network, with **Allow private network address** on |
| Request body size | At least 16 MB | A signed body may be up to 16 MB, such as a large batch of changes |
| Read timeout | At least 5 minutes | A slow answer may take up to 5 minutes before the caller gives up |
| Buffering of answers | Off for `/zooid/content/file/`, `/zooid/content/companion/`, `/zooid/peer/stream/`, and `/zooid/depot/file/` | These stream whole files. Buffering delays playback and fills the proxy's disk |
| Range requests | Passed through | Players seek with ranges, and downloads resume with them |
| Caching | Off for `/zooid/` | Every answer is signed for one call only, so a cached answer never fits another |

## The Caller's Address

**Address lock** on a connection checks the address a call comes from. Behind a proxy, Jellyfin sees the proxy's address unless the proxy is listed under **Dashboard > Networking > Known proxies** and sends `X-Forwarded-For`. Add the proxy there before setting an **Address lock**.

## Server URLs

Each server's **Server URLs**, under **Settings > This server**, are the addresses other servers use. Behind a proxy, list the address the proxy answers at, such as `https://media.example.com`, with the base path when there is one, such as `https://media.example.com/jellyfin`. A server on the same network may also be reached at a private address, such as `http://192.168.1.20:8096`. List that one too, and turn on **Allow private network address** for that address on the other server.

Zooid calls other servers directly. It does not use the outgoing proxy set for the system or in `HTTP_PROXY`, so each server must be able to reach the others' **Server URLs** itself.

## Examples

### nginx

```nginx
location / {
    proxy_pass http://127.0.0.1:8096;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 600s;
    proxy_send_timeout 600s;
    client_max_body_size 32m;
}

location ~ ^/zooid/(content/(file|companion)|peer/stream|depot/file)/ {
    proxy_pass http://127.0.0.1:8096;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_buffering off;
    proxy_read_timeout 3600s;
}
```

nginx passes custom headers, the query, and `Range` unchanged by default. Leave `gzip` as it is, since nginx compresses only for callers that ask. Keep `proxy_pass` without a trailing path, so the path reaches Jellyfin as it came.

### Caddy

```caddy
media.example.com {
    request_body {
        max_size 32MB
    }
    reverse_proxy 127.0.0.1:8096 {
        flush_interval -1
        transport http {
            read_timeout 10m
        }
    }
}
```

Caddy passes the path, query, and headers unchanged and sets `X-Forwarded-For` itself. `flush_interval -1` streams files as they are read.

### Traefik

```yaml
http:
  routers:
    jellyfin:
      rule: Host(`media.example.com`)
      service: jellyfin
      tls: {}
  services:
    jellyfin:
      loadBalancer:
        servers:
          - url: http://127.0.0.1:8096
```

Traefik streams answers and passes headers unchanged by default. Leave out middlewares that rewrite paths, such as `stripPrefix`, unless Jellyfin's **Base URL** matches the prefix that stays.

### Cloudflare and Other CDNs

Set a cache rule that bypasses the cache for `/zooid/*`. Turn off features that change answers, such as Rocket Loader, minifying, and email obfuscation. Large files may break a CDN's terms, so files are best served without one, such as through a tunnel that does not cache.

## Troubleshooting

| Symptom | Cause |
| :--- | :--- |
| "The connected server's answer did not match its signature." | The proxy changed an answer's body or status, or cached it |
| "The connected server's answer was not signed." | The proxy dropped the `X-Zooid-` headers from an answer, or answered with a page of its own |
| Every call to this server is refused | The proxy changed the path, query, or a header, or **Address lock** sees the proxy's address |
| "The other server could not be reached. This server tries again every few minutes." when joining | The join code's address does not point at the proxy's public address, or the proxy cannot be reached from this server |
| A joined server never shows as **Connected** | Its **Server URLs** do not point at the proxy's public address, so this server cannot call it back |
| Playback through a link starts slowly or stalls | Buffering is on for the stream routes |
| A clock error, `412`, on every call | The proxy turned the answer into its own page, so the signed time never arrived. Pass the status through |
