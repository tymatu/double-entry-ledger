# syntax=docker/dockerfile:1
# Build the Angular app, then serve the static bundle with nginx (which also proxies the API).

FROM node:22-alpine AS build
WORKDIR /app
COPY package*.json ./
RUN npm ci
COPY . .
RUN npm run build

FROM nginx:1.27-alpine AS runtime
COPY --from=build /app/dist/web/browser /usr/share/nginx/html
# Processed by the image's envsubst entrypoint at start: ${LEDGER_API_KEY} is filled from the env.
COPY nginx.conf /etc/nginx/templates/default.conf.template
EXPOSE 80
