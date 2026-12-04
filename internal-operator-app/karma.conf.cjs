// Karma configuration for the operator unit tests (same setup as admin-app).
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
      dir: "coverage/internal-operator-app",
      reporters: [{ type: "text-summary" }, { type: "html" }],
    },
  });
};
