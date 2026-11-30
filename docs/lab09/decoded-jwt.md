# Декодовані JWT (Лаб. 09)

Header і payload показано повністю, підписи не наводяться. Токени отримано на стенді 30.11.2026 (локальні, вже прострочені).

## 1. Auth Service (Ч.1) — access token користувача з роллю User

HS256, спільний ключ Jwt:SecretKey; sub = userId, unique_name = username, role — ролі; lifetime 15 хв (exp − iat = 900 с). Refresh token у JWT не потрапляє — він лише в HttpOnly cookie.

```json
{
  "header": {
    "alg": "HS256",
    "typ": "JWT"
  },
  "payload": {
    "sub": "464602da-0c45-4775-bc12-a5ed5171c4e5",
    "unique_name": "olena8134",
    "email": "olena8134@example.com",
    "jti": "1ba6ec73181f49d582e12b6f093dfd2b",
    "iat": 1796049332,
    "role": "User",
    "nbf": 1796049332,
    "exp": 1796050232,
    "iss": "cinema-auth",
    "aud": "cinema-platform"
  }
}
```

## 2. Auth Service — адміністратор (ролі User і Admin)

Ролі в токені дозволяють сервісам перевіряти доступ без звернення до БД Auth Service.

```json
{
  "header": {
    "alg": "HS256",
    "typ": "JWT"
  },
  "payload": {
    "sub": "85aa6137-488d-4eb5-ab4e-7dad2db13f93",
    "unique_name": "admin",
    "email": "admin@cinema.local",
    "jti": "ab1ad90213f349c7b3b52b6d192d5196",
    "iat": 1796049333,
    "role": [
      "User",
      "Admin"
    ],
    "nbf": 1796049333,
    "exp": 1796050233,
    "iss": "cinema-auth",
    "aud": "cinema-platform"
  }
}
```

## 3. IdentityServer (Ч.2) — Client Credentials, aggregator_service

Немає sub (user context): лише client_id і scopes bookings.read / catalog.read / reviews.read; aud — три ApiResource.

```json
{
  "header": {
    "alg": "RS256",
    "kid": "770F27E71B133E9462A1283A2259AB8D",
    "typ": "at+jwt"
  },
  "payload": {
    "iss": "http://localhost:5200",
    "nbf": 1796049334,
    "iat": 1796049334,
    "exp": 1796050234,
    "aud": [
      "bookings_api",
      "catalog_api",
      "reviews_api"
    ],
    "scope": [
      "bookings.read",
      "catalog.read",
      "reviews.read"
    ],
    "client_id": "aggregator_service",
    "jti": "A7E7884FBC6AA5F6EC959731FE8234C3"
  }
}
```

## 4. IdentityServer — Authorization Code + PKCE (client swagger), користувач alice

Є sub і role; scope містить openid / profile і bookings.read / bookings.write; aud = bookings_api.

```json
{
  "header": {
    "alg": "RS256",
    "kid": "770F27E71B133E9462A1283A2259AB8D",
    "typ": "at+jwt"
  },
  "payload": {
    "iss": "http://localhost:5200",
    "nbf": 1796049334,
    "iat": 1796049334,
    "exp": 1796050234,
    "aud": "bookings_api",
    "scope": [
      "openid",
      "profile",
      "roles",
      "bookings.read",
      "bookings.write"
    ],
    "amr": [
      "pwd"
    ],
    "client_id": "swagger",
    "sub": "85e1e2d6-7ba2-4840-b09c-74295d5d3513",
    "auth_time": 1796049334,
    "idp": "local",
    "email": "alice@cinema.local",
    "role": "admin",
    "sid": "EE0D8DB90371ACD71C65C5E84C4F07CC",
    "jti": "41A3C62A5A58A074F2FC43884833701D"
  }
}
```

## 5. Keycloak (Ч.3) — RPT менеджера max.manager для bookings-api

authorization.permissions: bookings:read, bookings:update, bookings:approve — є update, немає delete → PUT 200, DELETE 403.

```json
{
  "header": {
    "alg": "RS256",
    "typ": "JWT",
    "kid": "Ndvdqi8RDIqbEFMMC6VzXQS3t14Gae9Ax4LR2rYpRk0"
  },
  "payload": {
    "exp": 1796050235,
    "iat": 1796049335,
    "jti": "ntrtna:cf79392e-1158-fb26-59b1-097666bb6c0f",
    "iss": "http://localhost:8090/realms/CinemaRealm",
    "aud": "bookings-api",
    "sub": "0c8e5dda-b3dc-4843-a6d1-c5e9ac65fd66",
    "typ": "Bearer",
    "azp": "cinema-tests",
    "sid": "6BIDutTlgGq_-ty93yXN1ejp",
    "acr": "1",
    "realm_access": {
      "roles": [
        "manager",
        "offline_access",
        "uma_authorization",
        "default-roles-cinemarealm"
      ]
    },
    "resource_access": {
      "account": {
        "roles": [
          "manage-account",
          "manage-account-links",
          "view-profile"
        ]
      }
    },
    "authorization": {
      "permissions": [
        {
          "scopes": [
            "bookings:read",
            "bookings:update",
            "bookings:approve"
          ],
          "rsid": "01748094-62a7-4d8f-9aff-b0d7ed6e1266",
          "rsname": "bookings"
        }
      ]
    },
    "scope": "email profile",
    "email_verified": true,
    "name": "Max Manager",
    "preferred_username": "max.manager",
    "given_name": "Max",
    "family_name": "Manager",
    "email": "max.manager@cinema.local"
  }
}
```

## 6. Keycloak — RPT адміністратора anna.admin для payments-api

Лише admin має permissions на payments-api; manager / user / guest RPT для payments-api не отримують (403 від Keycloak).

```json
{
  "header": {
    "alg": "RS256",
    "typ": "JWT",
    "kid": "Ndvdqi8RDIqbEFMMC6VzXQS3t14Gae9Ax4LR2rYpRk0"
  },
  "payload": {
    "exp": 1796050235,
    "iat": 1796049335,
    "jti": "ntrtna:8ce4b042-99c4-4cfe-9f5c-e519c957b565",
    "iss": "http://localhost:8090/realms/CinemaRealm",
    "aud": "payments-api",
    "sub": "e9e65e19-973e-41cc-b301-3aa6c8f1a75a",
    "typ": "Bearer",
    "azp": "cinema-tests",
    "sid": "q7Uk5GxPt8J5KFeqDGoMt2dy",
    "acr": "1",
    "realm_access": {
      "roles": [
        "offline_access",
        "admin",
        "uma_authorization",
        "default-roles-cinemarealm"
      ]
    },
    "resource_access": {
      "account": {
        "roles": [
          "manage-account",
          "manage-account-links",
          "view-profile"
        ]
      }
    },
    "authorization": {
      "permissions": [
        {
          "scopes": [
            "payments:process",
            "payments:refund",
            "payments:read"
          ],
          "rsid": "bb2a2199-4491-446e-b678-ba8a656629c1",
          "rsname": "payments"
        }
      ]
    },
    "scope": "email profile",
    "email_verified": true,
    "name": "Anna Admin",
    "preferred_username": "anna.admin",
    "given_name": "Anna",
    "family_name": "Admin",
    "email": "anna.admin@cinema.local"
  }
}
```
