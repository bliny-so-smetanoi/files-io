// CloudFront Function (cloudfront-js-2.0), viewer-request on the frontend distribution only.
// Extensionless paths such as /f/<token> are Angular routes and get index.html;
// real files (main-ABC.js, config.json, favicon.ico) pass through unchanged.
function handler(event) {
  var request = event.request;
  var uri = request.uri;
  var lastSegment = uri.substring(uri.lastIndexOf('/') + 1);
  if (lastSegment.indexOf('.') === -1) {
    request.uri = '/index.html';
  }
  return request;
}
