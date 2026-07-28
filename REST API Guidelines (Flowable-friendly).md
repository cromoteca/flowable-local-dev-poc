# REST API Guidelines (Flowable-friendly)

These notes are aimed at developers building APIs that Flowable can import via OpenAPI / Swagger Generator.

We follow the Microsoft REST API Guidelines by default (verbs, URLs, status codes, etc.). The only real exceptions are the bits Flowable is picky about: list responses, pagination params, and OpenAPI schema shape.

## Naming & URLs

- **Properties/params:** use `camelCase` for anything new (example: `productOwner`).
- **Legacy:** `snake_case` is OK if the resource already uses it — just don't mix casings within the same resource.
- **Collections:** plural nouns (`/products`, `/users`).
- **URL segments:** kebab-case (`/portfolio-containers`).
- **No "action" URLs:** don't do `/getProducts`; do `GET /products`.

## Flowable requirements (don't fight these)

Flowable's OpenAPI importer + UI components are strict. If we miss these, imports fail or the Data Table won't work.

### List/search response envelope (required)

All list/search endpoints must return:

```json
{
  "data": [
    { "id": "1", "name": "Product A" },
    { "id": "2", "name": "Product B" }
  ],
  "total": 100,
  "start": 0,
  "sort": "id",
  "order": "asc",
  "size": 10
}
```

- `data`: the items.
- `total`: required (Flowable needs it for paging).
- `start` / `size`: required (Flowable uses offset paging).
- `sort` / `order`: echo back what was applied (or defaults).

### Pagination/search query params (required)

Flowable sends these (not OData):

- `start` (integer, default `0`)
- `size` (integer, default `10`)
- `search` (string)
- `sort` (string)
- `order` (string: `asc` or `desc`)

**Important:** Flowable's OpenAPI generator only supports primitive query params (string/integer/boolean). Don't use arrays/objects in query params. Although, repeated params can be simulated in Flowable with a request handler on the operation:

```groovy
/**
 * This snippet convert `status=pending,active` to `status=pending&status=active`
 */
import org.springframework.web.util.UriComponentsBuilder
def originalUrl = flwHttpRequest.getUrl()
def builder = UriComponentsBuilder.fromUriString(originalUrl)
builder.replaceQueryParam("status")
status.split(",").each { s -> builder.queryParam("status", s.trim()) }
flwHttpRequest.setUrl(builder.build(true).toUriString())
```

### OpenAPI schema rules (required)

Flowable's importer is strict; breaking these commonly causes errors like `Unsupported schema type: ObjectSchema`.

- **No anonymous inline objects:** define schemas under `components/schemas` and `$ref` them.
- **No generic arrays:** array items must be a concrete schema (use `$ref`).
- **No polymorphism:** don't use `oneOf` / `anyOf` / `allOf`.
- **Avoid free-form maps:** don't use `additionalProperties: true`.

## CRUD endpoints for Data Object Data Table

Flowable reference: Data Object Data Table

For each entity (example: contacts), expose:

- `GET /contacts` (search)
- `POST /contacts` (create)
- `GET /contacts/{id}` (findById)
- `PUT /contacts/{id}` (update)

**Tip:** use stable operation ids like `searchContacts`, `createContact`, `findContactById`, `updateContact`.

## Versioning

Use URI versioning (Microsoft guideline). Format: `v{major}`.

Example: `GET /v1/products`

## Error responses

Use standard HTTP status codes (400, 401, 403, 404, 500) and a consistent body so the UI can show something useful:

```json
{
  "type": "https://example.com/probs/invalid-input",
  "title": "Invalid input",
  "status": 400,
  "detail": "The 'name' field is required.",
  "instance": "/api/products/123",
  "errors": [
    {
      "field": "name",
      "issue": "Missing required field."
    }
  ]
}
```

## OpenAPI starting point

Keep it simple and Flowable-compatible: named schemas + a named list wrapper.

```yaml
components:
  schemas:
    Product:
      type: object
      properties:
        id: { type: string }
        name: { type: string }
    ProductList:
      type: object
      properties:
        data:
          type: array
          items:
            $ref: '#/components/schemas/Product'
        total: { type: integer }
        start: { type: integer }
        sort: { type: string }
        order: { type: string, enum: [asc, desc] }
        size: { type: integer }
```
