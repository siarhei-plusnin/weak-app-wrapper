# Keep the Node major in sync with .nvmrc, which CI reads.
FROM node:26-alpine AS build

WORKDIR /app

COPY package.json package-lock.json ./
RUN npm ci

COPY . .
RUN npm run build

FROM nginx:1.29-alpine

COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist/weak-app-dashboard/browser/ /usr/share/nginx/html/

EXPOSE 80
