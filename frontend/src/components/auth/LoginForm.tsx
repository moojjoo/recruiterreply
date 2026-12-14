import React, { useEffect, useState } from "react";
import { useSearchParams } from "react-router-dom";
import { useAuth } from "../../hooks/useAuth";
import { useToast } from "../../hooks/useToast";
import { Input } from "../common/Input";
import { Button } from "../common/Button";
import { Card } from "../common/Card";
import { authService } from "../../services/api/authService";
import { trackProductEvent } from "../../utils/productAnalytics";
import { isCookieAuthEnabled } from "../../services/authMode";

export const LoginForm: React.FC = () => {
  const cookieAuthEnabled = isCookieAuthEnabled();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [loading, setLoading] = useState(false);
  const [googleLoading, setGoogleLoading] = useState(false);
  const [formError, setFormError] = useState("");
  const { login } = useAuth();
  const { showToast } = useToast();
  const [searchParams] = useSearchParams();
  const callbackError = searchParams.get("error");
  // The Cognito BFF returns here with a fixed code and no details. A Google
  // identity whose email already belongs to another account lands here too:
  // it is never linked silently, so point to the explicit linking path.
  const googleAuthError =
    callbackError === "google_auth_failed"
      ? "Google sign-in could not be completed. Please try again."
      : callbackError === "cognito_auth_failed"
        ? "Sign-in could not be completed. Please try again. If you already use RecruiterReply with this email, continue with email and link Google from your profile."
        : "";
  const googleAuthFailed = googleAuthError !== "";

  useEffect(() => {
    if (googleAuthError) showToast(googleAuthError, "error", 0);
  }, [googleAuthError, showToast]);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setFormError("");
    setLoading(true);
    try {
      await login(email, password);
      trackProductEvent("login", { method: "password" });
      showToast("Logged in successfully!", "success");
      window.location.href = "/dashboard";
    } catch (error) {
      const message =
        error instanceof Error && error.message
          ? `Login failed: ${error.message}`
          : "Login failed. Please try again.";
      setFormError(message);
      showToast(message, "error", 0);
    } finally {
      setLoading(false);
    }
  };

  const handleCognitoLogin = async () => {
    setGoogleLoading(true);
    try {
      const response = await authService.cognitoLoginStart();
      window.location.href = response.data.authorizationUrl;
    } catch {
      showToast("Login is currently unavailable.", "error");
      setGoogleLoading(false);
    }
  };

  const handleCognitoGoogleLogin = async () => {
    setGoogleLoading(true);
    try {
      const response = await authService.cognitoLoginStart("Google");
      window.location.href = response.data.authorizationUrl;
    } catch {
      showToast("Google login is currently unavailable.", "error");
      setGoogleLoading(false);
    }
  };

  const handleGoogleLogin = async () => {
    setGoogleLoading(true);
    try {
      const response = await authService.googleLoginStart();
      window.location.href = response.data.redirectUrl;
    } catch {
      showToast("Google login is currently unavailable.", "error");
      setGoogleLoading(false);
    }
  };

  if (cookieAuthEnabled) {
    return (
      <Card elevated>
        <h2 className="text-2xl font-bold mb-6">Login</h2>
        {(formError || googleAuthFailed) && (
          <p role="status" aria-live="assertive" className="error-text">
            {formError || googleAuthError}
          </p>
        )}
        <p className="text-gray-600 mb-6">
          Continue securely through RecruiterReply&apos;s hosted sign-in.
        </p>
        <div className="space-y-3">
          <Button type="button" variant="primary" isLoading={googleLoading} className="w-full" onClick={handleCognitoGoogleLogin}>
            Continue with Google
          </Button>
          <Button type="button" variant="secondary" isLoading={googleLoading} className="w-full" onClick={handleCognitoLogin}>
            Continue with email
          </Button>
        </div>
      </Card>
    );
  }

  return (
    <Card elevated>
      <h2 className="text-2xl font-bold mb-6">Login</h2>
      <form onSubmit={handleSubmit} className="space-y-4">
        {(formError || googleAuthFailed) && (
          <p role="status" aria-live="assertive" className="error-text">
            {formError || googleAuthError}
          </p>
        )}
        <Input
          type="email"
          label="Email"
          value={email}
          onChange={(e) => setEmail(e.target.value)}
          placeholder="you@example.com"
          required
        />
        <Input
          type="password"
          label="Password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          placeholder="••••••••"
          required
        />
        <Button type="submit" isLoading={loading} className="w-full">
          Sign In
        </Button>
      </form>

      <div className="mt-4">
        <Button
          type="button"
          variant="secondary"
          isLoading={googleLoading}
          className="w-full"
          onClick={handleGoogleLogin}
        >
          Continue with Google
        </Button>
      </div>

      <p className="text-sm mt-4">
        <a href="/forgot-password" className="text-primary-600 hover:underline font-medium">
          Forgot password or need to set one?
        </a>
      </p>
      <p className="text-sm text-gray-600 mt-4">
        Don't have an account?{" "}
        <a
          href="/register"
          className="text-primary-600 hover:underline font-medium"
        >
          Sign up
        </a>
      </p>
    </Card>
  );
};
