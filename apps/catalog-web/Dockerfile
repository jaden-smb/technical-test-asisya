FROM node:24.22.1-alpine AS build
WORKDIR /app
COPY apps/catalog-web/package.json apps/catalog-web/package-lock.json ./
RUN CYPRESS_INSTALL_BINARY=0 npm ci --no-audit --no-fund
COPY apps/catalog-web/ ./
ARG VITE_API_BASE_URL=/api
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.30-alpine AS runtime
COPY infrastructure/nginx/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080
