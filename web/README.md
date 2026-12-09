# FinLedger web

Angular 20 front end for the FinLedger API. See the [main README](../README.md) for the full picture.

```bash
npm ci
npm start          # http://localhost:4200, proxies /api to http://localhost:5080
npm test           # Jasmine/Karma unit tests
npx ng build       # production build in dist/
```

Layout:

- `src/app/core`: typed API client, auth service, interceptor and guards, CSV statement parser.
- `src/app/features`: one lazy-loaded standalone component per page.
