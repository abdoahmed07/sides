// Small checks for values that come from the client

// text with something in it
function isText(value) {
  return typeof value === "string" && value.trim() !== "";
}

// a whole number that fits in a PostgreSQL integer
function isId(value) {
  return Number.isInteger(value) && value > 0 && value <= 2147483647;
}

module.exports = { isText, isId };
