| Endpoint | Permission | admin | manager | user | guest |
|---|---|---|---|---|---|
| `GET /api/bookings` | bookings:read | 200 | 200 | 200 | 403 |
| `POST /api/bookings` | bookings:create | 400 | 403 | 400 | 403 |
| `PUT /api/bookings/1` | bookings:update | 200 | 200 | 403 | 403 |
| `DELETE /api/bookings/999999` | bookings:delete | 404 | 403 | 403 | 403 |
| `POST /api/bookings/999999/approve` | bookings:approve | 404 | 404 | 403 | 403 |
| `GET /api/movies` | catalog:read | 200 | 200 | 200 | 200 |
| `POST /api/movies` | catalog:create | 400 | 403 | 403 | 403 |
| `PUT /api/movies/1` | catalog:update | 200 | 200 | 403 | 403 |
| `DELETE /api/movies/999999` | catalog:delete | 404 | 403 | 403 | 403 |
| `POST /api/movies/1/publish` | catalog:publish | 409 | 409 | 403 | 403 |
| `GET /api/payments` | payments:read | 200 | 403 | 403 | 403 |
| `POST /api/payments/process` | payments:process | 200 | 403 | 403 | 403 |
| `POST /api/payments/refund` | payments:refund | 404 | 403 | 403 | 403 |

RPT за resource server (200 — видано, 403 — немає жодного permission): {'admin': {'bookings-api': 200, 'catalog-api': 200, 'payments-api': 200}, 'manager': {'bookings-api': 200, 'catalog-api': 200, 'payments-api': 403}, 'user': {'bookings-api': 200, 'catalog-api': 200, 'payments-api': 403}, 'guest': {'bookings-api': 403, 'catalog-api': 200, 'payments-api': 403}}
manager RPT bookings-api: {"iss": "http://localhost:8090/realms/CinemaRealm", "aud": "bookings-api", "preferred_username": "max.manager", "realm_access": {"roles": ["manager", "offline_access", "uma_authorization", "default-roles-cinemarealm"]}, "authorization": {"permissions": [{"scopes": ["bookings:read", "bookings:update", "bookings:approve"], "rsid": "01748094-62a7-4d8f-9aff-b0d7ed6e1266", "rsname": "bookings"}]}}
