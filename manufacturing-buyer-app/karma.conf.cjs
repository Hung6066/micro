// Karma configuration for the buyer unit tests (same setup as internal-operator-app).
module.exports = function (config) {
  config.set({
    basePath: "",
    frameworks: ["jasmine", "@angular-devkit/build-angular"],
    plugins: [
      require("karma-jasmine"),
      require("karma-chrome-launcher"),
      require("karma-jasmine-html-reporter"),
      require("karma-coverage"),
      require("@angular-devkit/build-angular/plugins/karma"),
    ],
    reporters: ["progress", "kjhtml"],
    coverageReporter: {
      dir: "coverage/manufacturing-buyer-app",
      reporters: [{ type: "text-summary" }, { type: "html" }],
    },
  });
};
