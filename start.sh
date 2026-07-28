#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

echo ""
echo "==> Stopping Docker services..."
docker compose down --remove-orphans

echo ""
echo "==> Building Flowable JARs (Maven)..."
./mvnw -q package -DskipTests

echo ""
echo "==> Starting Docker services..."
docker compose up -d --build

echo ""
echo "==> Installing Angular dependencies..."
cd angular-app
npm install --silent
cd ..

echo ""
echo "==> All backend services started."
echo "    Flowable Work:    http://localhost:8080"
echo "    Flowable Design:  http://localhost:8888"
echo "    Fruit API:        http://localhost:8090/swagger-ui/index.html"
echo "    Keycloak:         http://localhost:8180"
echo ""
echo "==> Starting Angular dev server — http://localhost:4200  (Ctrl+C to stop)"
echo ""
cd angular-app
exec ng serve
