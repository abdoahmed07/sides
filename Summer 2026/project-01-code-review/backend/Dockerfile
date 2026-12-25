# The backend as an image. "docker compose up" one folder up starts it together with a database.
FROM node:24-alpine
WORKDIR /app

# The packages come first, so they are only installed again when they change
COPY package.json package-lock.json ./
RUN npm ci --omit=dev

COPY src ./src

# Not root: a hole in the app shouldn't open the whole container
USER node
EXPOSE 3000
CMD ["node", "src/index.js"]
