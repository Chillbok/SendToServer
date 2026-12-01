(function () {
  "use strict";

  var form = document.getElementById("login-form");
  var password = document.getElementById("password");
  var error = document.getElementById("login-error");
  var button = form.querySelector("button[type=submit]");

  function nextPath() {
    var next = new URLSearchParams(window.location.search).get("next");
    if (!next || next.charAt(0) !== "/" || next.charAt(1) === "/") return "/";
    return next;
  }

  form.addEventListener("submit", function (event) {
    event.preventDefault();
    error.hidden = true;
    button.disabled = true;

    fetch("/api/login", {
      method: "POST",
      headers: { "Content-Type": "application/json", Accept: "application/json" },
      body: JSON.stringify({ password: password.value }),
    })
      .then(function (response) {
        if (response.ok) {
          window.location.href = nextPath();
          return;
        }
        return response.json().catch(function () { return null; }).then(function (body) {
          error.textContent = (body && body.error) || "로그인에 실패했습니다.";
          error.hidden = false;
          password.select();
        });
      })
      .catch(function () {
        error.textContent = "서버에 연결할 수 없습니다.";
        error.hidden = false;
      })
      .finally(function () {
        button.disabled = false;
      });
  });
})();
