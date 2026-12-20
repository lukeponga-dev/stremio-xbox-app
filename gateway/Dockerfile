FROM node:24-alpine

WORKDIR /app
ENV NODE_ENV=production

COPY package.json server.mjs manage.mjs config.example.json ./

RUN addgroup -S gateway && adduser -S gateway -G gateway \
    && chown -R gateway:gateway /app

USER gateway
EXPOSE 18470

HEALTHCHECK --interval=30s --timeout=5s --start-period=5s --retries=3 \
  CMD node -e "fetch('http://127.0.0.1:' + (process.env.GATEWAY_PORT || 18470) + '/healthz').then(r => process.exit(r.ok ? 0 : 1)).catch(() => process.exit(1))"

CMD ["node", "server.mjs"]
