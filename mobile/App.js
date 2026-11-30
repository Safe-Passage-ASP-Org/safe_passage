import React, { useEffect, useState } from 'react';
import { ActivityIndicator, AppState, Image, Text, View } from 'react-native';
import { NavigationContainer, DarkTheme } from '@react-navigation/native';
import { createNativeStackNavigator } from '@react-navigation/native-stack';
import { createBottomTabNavigator } from '@react-navigation/bottom-tabs';
import { Ionicons } from '@expo/vector-icons';
import { StatusBar } from 'expo-status-bar';
import * as Notifications from 'expo-notifications';

// Screens
import LoginScreen from './screens/LoginScreen';
import DeviceEnrollmentScreen from './screens/DeviceEnrollmentScreen';
import MfaApprovalScreen from './screens/MfaApprovalScreen';
import DashboardScreen from './screens/DashboardScreen';
import DevicesScreen from './screens/DevicesScreen';
import ActivityScreen from './screens/ActivityScreen';
import SettingsScreen from './screens/SettingsScreen';
import NotificationsScreen from './screens/NotificationsScreen';
import OrganizationsScreen from './screens/OrganizationsScreen';
import OrganizationDetailsScreen from './screens/OrganizationDetailsScreen';

// Services
import { getToken, logout, validateSession } from './services/AuthService';
import { setMfaRequestHandler, startMfaRealtime, stopMfaRealtime } from './services/RealtimeService';
import { navigationRef } from './services/NavigationService';

const Stack = createNativeStackNavigator();
const MainStack = createNativeStackNavigator();
const Tab = createBottomTabNavigator();

const MainTabs = () => (
  <Tab.Navigator
    screenOptions={({ route }) => ({
      tabBarIcon: ({ focused, color, size }) => {
        const icons = {
          Dashboard: focused ? 'shield-checkmark' : 'shield-checkmark-outline',
          Devices:   focused ? 'hardware-chip'    : 'hardware-chip-outline',
          Activity:  focused ? 'list'             : 'list-outline',
          Settings:  focused ? 'settings'         : 'settings-outline',
          Notifications: focused ? 'notifications' : 'notifications-outline',
          Organizations: focused ? 'business' : 'business-outline',
        };
        return <Ionicons name={icons[route.name]} size={size} color={color} />;
      },
      tabBarActiveTintColor: '#0ea5e9',
      tabBarInactiveTintColor: '#64748b',
      tabBarStyle: { backgroundColor: '#0f172a', borderTopColor: '#1e293b' },
      headerStyle: { backgroundColor: '#0f172a' },
      headerTintColor: '#fff',
    })}
  >
    <Tab.Screen name="Dashboard" component={DashboardScreen} />
    <Tab.Screen name="Devices"   component={DevicesScreen} />
    <Tab.Screen name="Activity"  component={ActivityScreen} />
    <Tab.Screen name="Notifications" component={NotificationsScreen} />
    <Tab.Screen name="Organizations" component={OrganizationsScreen} />
    <Tab.Screen name="Settings"  component={SettingsScreen} />
  </Tab.Navigator>
);

const MainNavigator = () => (
  <MainStack.Navigator screenOptions={{
    headerStyle: { backgroundColor: '#0f172a' },
    headerTintColor: '#fff',
    contentStyle: { backgroundColor: '#020617' },
  }}>
    <MainStack.Screen name="Tabs" component={MainTabs} options={{ headerShown: false }} />
    <MainStack.Screen
      name="OrganizationDetails"
      component={OrganizationDetailsScreen}
      options={{ title: 'Organization' }}
    />
  </MainStack.Navigator>
);

const AppTheme = {
  ...DarkTheme,
  colors: {
    ...DarkTheme.colors,
    primary:      '#0ea5e9',
    background:   '#020617',
    card:         '#0f172a',
    text:         '#f8fafc',
    border:       '#1e293b',
    notification: '#ef4444',
  },
};

export default function App() {
  const [restoredSession, setRestoredSession] = useState(null);
  const [sessionNavigatorKey, setSessionNavigatorKey] = useState(0);

  useEffect(() => {
    let active = true;
    Notifications.setNotificationHandler({
      handleNotification: async () => ({
        shouldShowAlert: true,
        shouldPlaySound: true,
        shouldSetBadge: false,
      }),
    });
    const notificationSubscription = Notifications.addNotificationResponseReceivedListener((response) => {
      if (!navigationRef.isReady()) return;
      navigationRef.navigate('Main', { screen: 'Tabs', params: { screen: 'Notifications' } });
    });
    setMfaRequestHandler((details) => {
      if (!navigationRef.isReady()) return;
      const currentRoute = navigationRef.getCurrentRoute();
      if (currentRoute?.name === 'MfaApproval' && currentRoute?.params?.details?.requestId === details?.requestId) {
        return;
      }
      navigationRef.navigate('MfaApproval', { details });
    });
    (async () => {
      const token = await getToken();
      const sessionValid = token ? await validateSession() : false;
      if (!active) return;
      setRestoredSession(Boolean(token && sessionValid));
      if (token && sessionValid) await startMfaRealtime();
    })();
    return () => {
      active = false;
      notificationSubscription.remove();
      stopMfaRealtime();
    };
  }, []);

  useEffect(() => {
    let active = true;
    let checking = false;
    const checkSession = async () => {
      if (checking) return;
      checking = true;
      try {
        if (!await getToken()) return;
        if (await validateSession()) return;
        await logout();
        await stopMfaRealtime();
        if (!active) return;
        setRestoredSession(false);
        setSessionNavigatorKey((key) => key + 1);
      } finally {
        checking = false;
      }
    };

    const interval = setInterval(checkSession, 15000);
    const appStateSubscription = AppState.addEventListener('change', (state) => {
      if (state === 'active') checkSession();
    });
    return () => {
      active = false;
      clearInterval(interval);
      appStateSubscription.remove();
    };
  }, []);

  if (restoredSession === null) {
    return (
      <View style={{ flex: 1, alignItems: 'center', justifyContent: 'center', backgroundColor: '#020617', padding: 32 }}>
        <View style={{ width: 88, height: 88, borderRadius: 28, alignItems: 'center', justifyContent: 'center', backgroundColor: '#0f172a', borderWidth: 1, borderColor: '#1e293b' }}>
          <Image source={require('./assets/favicon.png')} style={{ width: 56, height: 56, borderRadius: 16 }} />
        </View>
        <Text style={{ color: '#f8fafc', fontSize: 24, fontWeight: '700', letterSpacing: -0.5, marginTop: 22 }}>Safe Passage</Text>
        <Text style={{ color: '#94a3b8', fontSize: 13, marginTop: 7 }}>Identity &amp; device security</Text>
        <ActivityIndicator color="#0ea5e9" size="small" style={{ marginTop: 32 }} />
      </View>
    );
  }

  return (
    <NavigationContainer theme={AppTheme} ref={navigationRef}>
      <StatusBar style="light" />
      <Stack.Navigator key={sessionNavigatorKey} initialRouteName={restoredSession ? 'Main' : 'Login'} screenOptions={{ headerShown: false }}>
        <Stack.Screen name="Login"       component={LoginScreen} />
        <Stack.Screen
          name="DeviceEnrollment"
          component={DeviceEnrollmentScreen}
          options={{ headerShown: true, title: 'Set up this phone', headerStyle: { backgroundColor: '#0f172a' }, headerTintColor: '#fff' }}
        />
        <Stack.Screen name="Main"        component={MainNavigator} />
        <Stack.Screen
          name="MfaApproval"
          component={MfaApprovalScreen}
          options={{ presentation: 'modal' }}
        />
      </Stack.Navigator>
    </NavigationContainer>
  );
}
