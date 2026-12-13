// postman-collection loads Faker's legacy generator API at module import time.
// The docs pipeline does not evaluate these Postman dynamic-variable generators.
const noop = function () { return ""; };
let fakerStub;
fakerStub = new Proxy(noop, {
  get(_target, property) {
    if (typeof property === "symbol" || property === "then") return undefined;
    if (property === "default") return fakerStub;
    return fakerStub;
  },
  apply() {
    return "";
  },
});
module.exports = fakerStub;
