// Dev-server proxy for `ng serve`. The API key comes from the environment (LEDGER_API_KEY),
// so no secret is committed. Without it, mutating/admin calls get 401 (the API fails closed).
module.exports = {
  '/api': {
    target: 'http://localhost:8080',
    secure: false,
    changeOrigin: true,
    pathRewrite: { '^/api': '' },
    headers: { 'X-Api-Key': process.env.LEDGER_API_KEY || '' },
  },
};
